namespace SoundMonitor.Core.Learning;

public enum SensorState { TooFewSounds, Fine, Silent, Weak }

/// <param name="Expected">Of the latest sounds, how many this sensor should have heard.</param>
/// <param name="Missed">How many of the very latest ones in a row it missed.</param>
/// <param name="OffDb">How much louder (+) or quieter (-) it hears than the others lead us to expect.</param>
public sealed record SensorCheck(string Id, SensorState State, int Heard, int Expected, int Missed, double? OffDb);

/// <summary>
/// Finds sensors that stopped hearing. From the sensors that did hear a sound it works out how loud the source was,
/// and from that how loud it had to be at every other sensor.
/// </summary>
public static class SensorHealth
{
    public const int Days = 30;
    const int Latest = 12, Enough = 4, InARow = 3;
    const double SpareDb = 10, WeakDb = -9;

    public static List<SensorCheck> Check(Terrain t, IReadOnlyList<Sensor> sensors, IEnumerable<Experience> alarms)
    {
        var at = sensors.ToDictionary(s => s.Id, s => s.At);
        var seen = sensors.ToDictionary(s => s.Id, _ => new List<(bool Heard, double? Off)>());
        foreach (var e in alarms.Where(a => a.Located && a.Class != SoundClass.Thunder).OrderByDescending(a => a.At))
        {
            var lasting = e.Class is SoundClass.Chainsaw or SoundClass.Vehicle;
            // how much the sound weakens on the way, whatever the source
            double Way(Pt p) => Acoustics.LevelDb(t, SoundKind.Rifle, e.Place, p) - Acoustics.SourceDb(SoundKind.Rifle);
            var heard = e.Reports.Where(r => at.ContainsKey(r.SensorId) && r.Class == e.Class).ToDictionary(r => r.SensorId);
            if (heard.Count < 3) continue;
            var source = heard.ToDictionary(h => h.Key, h => h.Value.LevelDb - Way(at[h.Key]));
            var noise = Median([.. heard.Values.Select(r => r.LevelDb - r.SnrDb)]);
            foreach (var s in sensors)
            {
                var list = seen[s.Id];
                if (list.Count >= Latest) continue;
                var others = source.Where(x => x.Key != s.Id).Select(x => x.Value).ToList();
                var expected = Median(others) + Way(s.At);
                var hears = e.Reports.Any(r => r.SensorId == s.Id);
                if (expected < noise + (lasting ? Acoustics.DetectLongDb : Acoustics.DetectDb) + SpareDb) continue;
                list.Add((hears, heard.TryGetValue(s.Id, out var r) ? r.LevelDb - expected : null));
            }
        }
        return [.. sensors.Select(s =>
        {
            var l = seen[s.Id];
            var off = l.Where(x => x.Off is not null).Select(x => x.Off!.Value).ToList();
            var heard = l.Count(x => x.Heard);
            double? db = off.Count > 0 ? Median(off) : null;
            var missed = l.TakeWhile(x => !x.Heard).Count();
            var state = missed >= InARow ? SensorState.Silent
                : l.Count < Enough ? SensorState.TooFewSounds
                : heard * 2 <= l.Count ? SensorState.Silent
                : off.Count >= Enough && db <= WeakDb ? SensorState.Weak : SensorState.Fine;
            return new SensorCheck(s.Id, state, heard, l.Count, missed, db);
        })];
    }

    static double Median(List<double> v)
    {
        v.Sort();
        return (v[(v.Count - 1) / 2] + v[v.Count / 2]) / 2;
    }
}
