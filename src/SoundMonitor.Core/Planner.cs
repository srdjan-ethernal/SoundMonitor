namespace SoundMonitor.Core;

public sealed record CoverCell(Pt At, int Hears, double? ExpectedM);
public sealed record Coverage(IReadOnlyList<CoverCell> Cells, double Share3, double Share4, double? MedianM);
public sealed record TrialResult(int Shots, int Heard, int Located, int RightClass, int InCircle, double? MedianM, double? P90M, int FarOff);
public sealed record PlanRow(int Sensors, double Share3, double Share4, TrialResult Trial);

/// <summary>Where to place sensors and what accuracy to expect.</summary>
public sealed class Planner(Pipeline pipeline)
{
    readonly Terrain _t = pipeline.Terrain;

    public Coverage Cover(IReadOnlyList<Sensor> sensors, SoundKind kind, Weather w, int across = 30)
    {
        var cells = ZonePoints(2 * _t.ZoneHalf / across).AsParallel().AsOrdered().Select(p =>
        {
            // at least one sensor must hear it by itself, otherwise nobody reports
            var by = sensors.Any(s => Acoustics.Hears(_t, kind, p, s.At, w.NoiseDb))
                ? sensors.Where(s => Acoustics.Helps(_t, kind, p, s.At, w.NoiseDb)).Select(s => s.At).ToList() : [];
            return new CoverCell(p, by.Count, pipeline.Locator.Expected(p, by, w.MeasuredTempC));
        }).ToList();
        return new(cells, cells.Average(c => c.Hears >= 3 ? 1.0 : 0), cells.Average(c => c.Hears >= 4 ? 1.0 : 0),
            Quantile([.. cells.Where(c => c.ExpectedM is not null).Select(c => c.ExpectedM!.Value)], 0.5));
    }

    /// <summary>Adds, one by one, the sensor that improves coverage most (goal: 4 sensors hear every point).</summary>
    public List<Sensor> Place(int count, SoundKind kind, Weather w)
    {
        var step = 2 * _t.ZoneHalf / 15;
        var points = ZonePoints(step).ToArray();
        var spots = new List<Pt>();
        for (var x = -1.2 * _t.ZoneHalf; x <= 1.2 * _t.ZoneHalf + 1; x += step)
            for (var y = -1.2 * _t.ZoneHalf; y <= 1.2 * _t.ZoneHalf + 1; y += step) spots.Add(new(x, y));
        var helps = spots.AsParallel().AsOrdered()
            .Select(s => points.Select(p => Acoustics.Helps(_t, kind, p, s, w.NoiseDb)).ToArray()).ToArray();
        var hears = spots.AsParallel().AsOrdered()
            .Select(s => points.Select(p => Acoustics.Hears(_t, kind, p, s, w.NoiseDb)).ToArray()).ToArray();

        var n = new int[points.Length];
        var heard = new bool[points.Length];
        var res = new List<Sensor>();
        var taken = new HashSet<int>();
        for (var k = 0; k < count; k++)
        {
            int best = -1; double bestGain = double.NegativeInfinity;
            for (var s = 0; s < spots.Count; s++)
            {
                if (taken.Contains(s)) continue;
                double gain = 0;
                for (var p = 0; p < points.Length; p++)
                    {
                    if (helps[s][p]) gain += n[p] switch { 0 => 1.0, 1 => 1.2, 2 => 1.5, 3 => 1.0, < 6 => 0.15, _ => 0.02 };
                    if (hears[s][p] && !heard[p]) gain += 1.5; // somebody must hear it by itself
                }
                // sensors spread apart give better accuracy
                var near = taken.Count == 0 ? 600 : taken.Min(i => spots[i].To(spots[s]));
                gain *= Math.Min(1, 0.4 + near / 1000);
                if (gain > bestGain) { bestGain = gain; best = s; }
            }
            taken.Add(best);
            for (var p = 0; p < points.Length; p++) { if (helps[best][p]) n[p]++; heard[p] |= hears[best][p]; }
            res.Add(new($"S{k + 1:00}", spots[best]));
        }
        return res;
    }

    /// <summary>Plays random sounds across the zone through the whole system and measures the real error.</summary>
    public TrialResult Trial(IReadOnlyList<Sensor> sensors, SoundKind kind, Weather w, int shots, int seed = 1)
    {
        var rnd = new Random(seed);
        var list = Enumerable.Range(0, shots).Select(i => new Synth.Shot(kind,
            new(_t.ZoneHalf * (2 * rnd.NextDouble() - 1), _t.ZoneHalf * (2 * rnd.NextDouble() - 1)),
            w with { WindToDeg = 360 * rnd.NextDouble() }, 360 * rnd.NextDouble(), rnd.Next())).ToList();
        var outs = list.AsParallel().Select(s => (s, o: pipeline.Run(s, sensors))).ToList();
        var fixes = outs.Where(x => x.o?.Fix is not null).Select(x => (Err: x.o!.Fix!.At.To(x.s.At), R: x.o.Fix.RadiusM)).ToList();
        double[] err = [.. fixes.Select(f => f.Err)];
        return new(shots, outs.Count(x => x.o is not null), fixes.Count, outs.Count(x => x.o?.Class == Expected(kind)),
            fixes.Count(f => f.Err <= f.R), Quantile(err, 0.5), Quantile(err, 0.9), fixes.Count(f => f.Err > 300 && f.Err > 2 * f.R));
    }

    public PlanRow Row(int count, SoundKind kind, Weather w, int shots)
    {
        var s = Place(count, kind, w);
        var c = Cover(s, kind, w, 20);
        return new(count, c.Share3, c.Share4, Trial(s, kind, w, shots));
    }

    public static SoundClass Expected(SoundKind k) => k switch
    {
        SoundKind.Rifle or SoundKind.Suppressed => SoundClass.Gunshot,
        SoundKind.Chainsaw => SoundClass.Chainsaw,
        SoundKind.Vehicle => SoundClass.Vehicle,
        SoundKind.Firecrackers => SoundClass.Firecrackers,
        _ => SoundClass.Thunder
    };

    IEnumerable<Pt> ZonePoints(double step)
    {
        for (var x = -_t.ZoneHalf + step / 2; x < _t.ZoneHalf; x += step)
            for (var y = -_t.ZoneHalf + step / 2; y < _t.ZoneHalf; y += step) yield return new(x, y);
    }

    static double? Quantile(double[] v, double q)
    {
        if (v.Length == 0) return null;
        Array.Sort(v);
        return v[(int)Math.Round(q * (v.Length - 1))];
    }
}

/// <summary>The surroundings determine sound loss and constant noise. The values are starting assumptions.</summary>
public enum Surroundings { Forest, Open, Urban }

public static class SurroundingsInfo
{
    public static double LossDbPerKm(this Surroundings s) => s switch { Surroundings.Forest => 20, Surroundings.Open => 8, _ => 25 };
    public static double NoiseDb(this Surroundings s) => s switch { Surroundings.Forest => 38, Surroundings.Open => 36, _ => 55 };
    /// <summary>Starting number of sensors for a zone, before the exact calculation. Chainsaws and vehicles are quieter and need a denser network.</summary>
    public static int SensorsFor(this Surroundings s, double zoneHalf, SoundKind kind = SoundKind.Rifle) =>
        Math.Clamp((int)Math.Round(4 * zoneHalf * zoneHalf / 1e6 * (s == Surroundings.Urban ? 2.2 : 1.1) * (kind is SoundKind.Chainsaw or SoundKind.Vehicle ? 2 : 1)), 5, 60);
}
