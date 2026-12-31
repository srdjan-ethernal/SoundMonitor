using SoundMonitor.Core.Recognition;

namespace SoundMonitor.Core.Field;

public enum Standing
{
    /// <summary>A person heard a chainsaw or a gunshot, or both the rules and the model heard a chainsaw.</summary>
    Reliable,
    /// <summary>It may be a chainsaw or a bang, and nobody has listened to it, or the person could not tell.</summary>
    ToCheck,
    /// <summary>The model heard something else, but nobody has listened to it.</summary>
    ProbablyNot,
    /// <summary>A person heard something harmless, or the rules heard a vehicle or thunder.</summary>
    Other
}

/// <param name="Person">What a person heard, or null if nobody has listened to it.</param>
public sealed record Entry(Find Find, Truth? Person, Standing Standing)
{
    /// <summary>What the report calls it: the person's word goes before the program's.</summary>
    public bool Chainsaw => Person is { } p and not Truth.CannotTell ? p == Truth.Chainsaw : Find.Class == SoundClass.Chainsaw;
}

/// <summary>Reliable chainsaws heard close to one place, with a longer time between the first and the last.</summary>
public sealed record Spot(Fix Best, IReadOnlyList<Entry> Times);

/// <summary>Sorts everything that was heard for the owner of the site. Nothing is left out.</summary>
public sealed record NightReport(IReadOnlyList<Entry> Entries, IReadOnlyList<Spot> Repeated)
{
    public const double SamePlaceM = 100, ApartMin = 10;

    public IReadOnlyList<Entry> Of(Standing s) => [.. Entries.Where(e => e.Standing == s)];

    public static NightReport Make(IReadOnlyList<Find> finds, IReadOnlyList<EarAnswer> answers)
    {
        var all = finds.OrderBy(f => f.FromUtc).Select(f => { var p = Answers.For(f, answers)?.Truth; return new Entry(f, p, Sort(f, p)); }).ToList();
        var spots = new List<(Fix First, List<Entry> Times)>();
        foreach (var e in all.Where(e => e is { Standing: Standing.Reliable, Chainsaw: true, Find.Fix: not null }).OrderBy(e => e.Find.Fix!.RadiusM))
        {
            var at = spots.FindIndex(s => s.First.At.To(e.Find.Fix!.At) <= SamePlaceM);
            if (at < 0) spots.Add((e.Find.Fix!, [e])); else spots[at].Times.Add(e);
        }
        // a short break in the same job is not a second visit
        return new(all, [.. spots.Select(s => new Spot(s.First, [.. s.Times.OrderBy(e => e.Find.FromUtc)]))
            .Where(s => (s.Times[^1].Find.FromUtc - s.Times[0].Find.ToUtc).TotalMinutes >= ApartMin).OrderByDescending(s => s.Times.Count)]);
    }

    static Standing Sort(Find f, Truth? person) => person switch
    {
        Truth.Chainsaw or Truth.Gunshot => Standing.Reliable,
        Truth.CannotTell => f.Class is SoundClass.Vehicle or SoundClass.Thunder ? Standing.Other : Standing.ToCheck,
        not null => Standing.Other,
        null => (f.Class, f.Trust) switch
        {
            (SoundClass.Chainsaw, Trust.Confirmed) => Standing.Reliable,
            (_, Trust.Doubtful or Trust.MaybeAnimal) => Standing.ProbablyNot,
            (SoundClass.Vehicle or SoundClass.Thunder, _) => Standing.Other,
            _ => Standing.ToCheck
        }
    };
}
