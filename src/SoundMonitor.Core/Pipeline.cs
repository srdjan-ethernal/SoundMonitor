namespace SoundMonitor.Core;

public sealed record Outcome(SoundClass Class, double Confidence, Fix? Fix, IReadOnlyList<SensorReport> Reports, string? NearestSensor);

/// <summary>The whole path: sound → sensors → recognition → location.</summary>
public sealed class Pipeline(Terrain terrain)
{
    readonly Locator _locator = new(terrain);
    public Terrain Terrain => terrain;
    public Locator Locator => _locator;

    public Outcome? Run(Synth.Shot shot, IReadOnlyList<Sensor> sensors)
    {
        var clips = new float[sensors.Count][];
        float[] Clip(int i) => clips[i] ??= Synth.Record(terrain, shot, sensors[i].At, i);
        var reports = new SensorReport?[sensors.Count];
        Parallel.For(0, sensors.Count, i =>
        {
            // too quiet even to compute: the sensor certainly does not hear it by itself
            if (Acoustics.LevelDb(terrain, shot.Kind, shot.At, sensors[i].At) < shot.Weather.NoiseDb - 10) return;
            reports[i] = Detector.Listen(sensors[i].Id, Clip(i), Synth.Quiet(shot.Weather, Rng.Mix(shot.Seed, i)));
        });
        return Fuse([.. reports.OfType<SensorReport>()], sensors, shot.Weather.MeasuredTempC, () =>
        {
            Parallel.For(0, sensors.Count, i => Clip(i));
            return clips;
        });
    }

    /// <summary>Server: joins sensor reports into one event.</summary>
    /// <param name="clips">Clips of all sensors, in the same order. Requested only for chainsaws and vehicles.</param>
    public Outcome? Fuse(IReadOnlyList<SensorReport> reports, IReadOnlyList<Sensor> sensors, double tempC, Func<float[][]> clips)
    {
        if (reports.Count == 0) return null;
        var (cls, conf) = Vote(reports);
        var same = reports.Where(r => r.Class == cls).ToList();
        var loudest = same.MaxBy(r => r.LevelDb)!.SensorId;
        // the level is known only for sensors that heard the sound by themselves
        var fix = cls is SoundClass.Chainsaw or SoundClass.Vehicle
            ? ByClips(cls, sensors, clips(), loudest, same.ToDictionary(r => r.SensorId, r => r.LevelDb), tempC).Fix
            : ByOnsets(cls, reports, sensors, tempC);
        return new(cls, conf, fix, reports, loudest);
    }

    /// <summary>What the sound is, by sensor votes. Louder and more certain votes count more.</summary>
    public static (SoundClass Class, double Confidence) Vote(IReadOnlyList<SensorReport> reports)
    {
        var votes = reports.GroupBy(r => r.Class).Select(g => (Class: g.Key, W: g.Sum(r => r.Confidence * Math.Max(1, r.SnrDb)))).ToList();
        var (cls, w) = votes.MaxBy(v => v.W);
        return (cls, w / votes.Sum(v => v.W) * reports.Where(r => r.Class == cls).Max(r => r.Confidence));
    }

    /// <summary>Location of a sound with a sharp onset.</summary>
    public Fix? ByOnsets(SoundClass cls, IReadOnlyList<SensorReport> reports, IReadOnlyList<Sensor> sensors, double tempC)
    {
        var byId = sensors.ToDictionary(s => s.Id);
        var silent = sensors.Where(s => reports.All(r => r.SensorId != s.Id)).ToList();
        return cls switch
        {
            SoundClass.Gunshot => _locator.ByTime([.. reports.Select(r => (byId[r.SensorId], r.Onsets, (double?)r.LevelDb))], tempC, silent),
            // in a series of bangs, one on this sensor is easily paired with the wrong one on another, so only the first counts
            SoundClass.Firecrackers => _locator.ByTime([.. reports.Where(r => r.Class == cls)
                .Select(r => (byId[r.SensorId], r.Onsets.Take(1).ToArray(), (double?)r.LevelDb))], tempC, silent),
            _ => null
        };
    }

    /// <summary>Location of a chainsaw or vehicle, by comparing clips with the loudest sensor.</summary>
    public (Fix? Fix, Dictionary<string, Onset[]> Delays) ByClips(SoundClass cls, IReadOnlyList<Sensor> sensors, IReadOnlyList<float[]> clips,
        string loudest, IReadOnlyDictionary<string, double> levels, double tempC)
    {
        var delays = Correlator.Delays([.. sensors.Select((s, i) => (s, clips[i]))], loudest, tempC);
        var found = _locator.ByTime([.. sensors.Select(s => (s, delays[s.Id], levels.TryGetValue(s.Id, out var l) ? l : (double?)null))], tempC);
        // low vehicle tones match by chance more easily, so more agreeing sensors are required
        return (cls == SoundClass.Vehicle && found?.SensorsUsed < 4 ? null : found, delays);
    }
}
