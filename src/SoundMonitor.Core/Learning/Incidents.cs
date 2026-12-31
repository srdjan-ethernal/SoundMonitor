namespace SoundMonitor.Core.Learning;

/// <summary>Alarms that probably belong to the same people: a series of shots, a chainsaw heard again, a vehicle right after.</summary>
/// <param name="Alarms">From the first to the last.</param>
/// <param name="MovedM">How far the sound moved between the first and the last location of the same type, if that is more than the error.</param>
public sealed record Incident(IReadOnlyList<Experience> Alarms, double? MovedM, string? MovedTo)
{
    public Experience Last => Alarms[^1];
}

public static class Incidents
{
    static readonly TimeSpan Same = TimeSpan.FromMinutes(20), Vehicle = TimeSpan.FromMinutes(30);

    public static List<Incident> Group(IEnumerable<Experience> alarms)
    {
        var groups = new List<List<Experience>>();
        foreach (var e in alarms.OrderBy(a => a.At))
        {
            var mine = groups.Where(g => g.Any(p => Belong(p, e))).ToList();
            var g = mine.FirstOrDefault();
            if (g is null) groups.Add(g = []);
            foreach (var other in mine.Skip(1)) { g.AddRange(other); groups.Remove(other); }
            g.Add(e);
            g.Sort((a, b) => a.At.CompareTo(b.At));
        }
        return [.. groups.Select(Describe)];
    }

    static bool Belong(Experience a, Experience b)
    {
        var dt = (b.At - a.At).Duration();
        var d = a.Place.To(b.Place) - a.RadiusM - b.RadiusM;
        if (a.Class == b.Class) return dt <= Same && d <= 400;
        // somebody arrives or leaves by vehicle
        return (a.Class == SoundClass.Vehicle || b.Class == SoundClass.Vehicle) && a.Class != SoundClass.Thunder && b.Class != SoundClass.Thunder
            && dt <= Vehicle && d <= 1200;
    }

    static Incident Describe(List<Experience> g)
    {
        var main = g.Where(e => e.Located).GroupBy(e => e.Class).Where(x => x.Count() > 1).MaxBy(x => x.Count())?.ToList();
        if (main is null) return new(g, null, null);
        Experience a = main[0], b = main[^1];
        var m = a.Place.To(b.Place);
        return m > a.RadiusM + b.RadiusM + 100 ? new(g, m, Direction(a.Place, b.Place)) : new(g, null, null);
    }

    public static string Direction(Pt a, Pt b)
    {
        string[] names = ["north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west"];
        var deg = (Math.Atan2(b.X - a.X, b.Y - a.Y) * 180 / Math.PI + 360) % 360;
        return names[(int)Math.Round(deg / 45) % 8];
    }
}
