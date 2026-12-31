using System.Globalization;
using SoundMonitor.Core;
using SoundMonitor.Core.Field;
using SoundMonitor.Core.Recognition;

namespace SoundMonitor.Web;

/// <summary>What was heard, written for the owner of the site: what is reliable, what to check, and what is not known.</summary>
public static class OwnerReport
{
    public const string FileName = "report.docx";
    static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-GB");

    public static void Save(string name, bool example, Trial t, SurveyResult v, IReadOnlyList<EarAnswer> answers)
    {
        var r = NightReport.Make(v.Finds, answers);
        var net = t.Recorders.Where(x => x.InNetwork).ToList();
        List<Entry> sure = [.. r.Of(Standing.Reliable)], check = [.. r.Of(Standing.ToCheck)], not = [.. r.Of(Standing.ProbablyNot)], other = [.. r.Of(Standing.Other)];
        var saws = sure.Count(e => e.Chainsaw);
        var shots = sure.Count - saws;
        var byEar = r.Entries.Count(e => e.Person is not null);

        var d = new WordFile().Title($"What was heard: {name}")
            .Note($"Recordings from {Long(net.Min(x => x.Files.Min(f => f.StartUtc)))} to {Long(net.Max(x => x.Files.Max(f => f.EndUtc)))}. {net.Count} recorders, {Hours(v.Hours)} covered by at least three of them.");
        if (example) d.Text("This is a made-up example from the simulation, not a field result.");

        d.Heading("In short");
        if (r.Entries.Count == 0) d.Text("Nothing stood out from the ordinary noise.");
        else
        {
            d.Text(saws == 0 ? "No chainsaw was reliably heard." : $"A chainsaw was reliably heard {Times(saws)}, for about {Words.Span(sure.Where(e => e.Chainsaw).Sum(Seconds))} in all."
                + (r.Repeated.Count > 0 ? $" In {Count(r.Repeated.Count, "place")} it was heard more than once." : ""));
            if (shots > 0) d.Text($"A person who listened to the recordings recognised a gunshot {Times(shots)}.");
            d.Text(check.Count == 0 ? "Nothing is left to check." : $"{Count(check.Count, "more sound")} may be a chainsaw or a bang and should be listened to before anybody acts on {(check.Count == 1 ? "it" : "them")}.");
            d.Text(byEar == 0 ? "Nobody has listened to the sounds yet. Everything below is what the program recognised." : $"A person has listened to {byEar} of the {r.Entries.Count} sounds.");
        }

        if (r.Entries.Count > 0) d.Text("The program recognises a sound in two ways. Rules look at how it starts, how long it lasts and how deep it is. A ready-made sound model compares it with many kinds of sound.");

        if (sure.Count > 0)
        {
            d.Heading("Reliably heard").Lead("Either a person recognised the sound, or both the rules and the model heard a chainsaw.");
            Table(d, t, sure);
        }
        if (r.Repeated.Count > 0)
        {
            d.Heading("Heard in the same place more than once").Lead($"Within {NightReport.SamePlaceM:0} m of the place shown, with at least {NightReport.ApartMin:0} minutes between the first and the last. It is worth looking there in daylight.");
            d.Table([4, 2, 6], ["Place", "Times", "When"], r.Repeated.Select(s => new[] { $"{Place(t, s.Best)}, within {Words.M(s.Best.RadiusM)}", s.Times.Count.ToString(En), string.Join(", ", s.Times.Select(e => Short(e.Find.FromUtc))) }));
        }
        if (check.Count > 0)
        {
            d.Heading("To be checked").Lead("The program is not certain about these. Each can be played on the page where this report was made.");
            Table(d, t, check);
        }
        if (not.Count > 0)
        {
            d.Heading("Probably something else").Lead("The sound model heard no chainsaw or bang in these. Nobody has listened to them, so they are listed all the same.");
            Table(d, t, not);
        }
        if (other.Count > 0)
        {
            d.Heading("Other sounds");
            d.Table([4, 2, 4, 4], ["Time", "Lasted", "Sound", "Recognised by"], other.Select(e => new[] { Short(e.Find.FromUtc), Words.Span(Seconds(e)), Sound(e), By(e) }));
        }

        var scores = Answers.Check(v.Finds, answers).Where(c => c.Answered > 0).ToList();
        if (scores.Count > 0)
        {
            d.Heading("How often the program was right").Lead("Compared with what people heard in the recordings. A few answers say little.");
            d.Table([3, 3, 2, 2], ["The program said", "Rating", "Listened to", "Right"], scores.Select(c => new[] { c.Class.Name(), c.Trust == Trust.NotChecked ? "None" : c.Trust.Name(), c.Answered.ToString(En), c.Right.ToString(En) }));
        }

        d.Heading("What this report cannot tell");
        d.Text("Quiet or distant sounds can be missed, so a quiet night does not prove that nobody was there.");
        d.Text("The circle around a place is calculated to hold the true place 9 times out of 10. Echoes and hills can make the error larger. A sound without a place was not heard clearly enough by enough recorders.");
        d.Text("The program often takes barking for a gunshot, and it cannot tell a permitted chainsaw from an illegal one.");
        foreach (var w in t.Warnings) d.Text($"About these recordings: {w}");
        if (!t.HasRelief) d.Text("The relief of the terrain was not used. In hilly terrain the places are less accurate.");
        d.Note($"Times are local and accurate to about 10 seconds. Report made on {DateTime.Now.ToString("d MMMM yyyy, HH:mm", En)}.");
        d.Save(Path.Combine(t.Folder, FileName));
    }

    static void Table(WordFile d, Trial t, List<Entry> all) => d.Table([6, 4, 5, 8, 7, 4], ["Time", "Lasted", "Sound", "Recognised by", "Place", "Within"],
        all.Select(e => new[] { Short(e.Find.FromUtc), Words.Span(Seconds(e)), Sound(e), By(e), e.Find.Fix is { } f ? Place(t, f) : "Not known", e.Find.Fix is { } g ? Words.M(g.RadiusM) : "–" }));

    static string Sound(Entry e) => e.Person is { } p and not Truth.CannotTell ? p.Name() : e.Find.Class.Name();

    static string By(Entry e) => e.Person switch
    {
        Truth.CannotTell => "Program; a person could not tell",
        not null => "A person who listened",
        null => e.Find.Trust switch
        {
            Trust.Confirmed => "Rules and model",
            Trust.Unsure => "Rules; model hears only an engine",
            Trust.Doubtful => "Rules; model hears no engine",
            Trust.MaybeChainsaw => "Model only",
            Trust.MaybeAnimal => "Rules; model hears an animal",
            _ => "Rules only"
        }
    };

    static string Place(Trial t, Fix f)
    {
        var (la, lo) = t.Origin.ToGeo(f.At);
        return string.Create(CultureInfo.InvariantCulture, $"{la:0.00000}, {lo:0.00000}");
    }

    static double Seconds(Entry e) => (e.Find.ToUtc - e.Find.FromUtc).TotalSeconds;
    static string Short(DateTime utc) => utc.ToLocalTime().ToString("d MMM HH:mm:ss", En);
    static string Long(DateTime utc) => utc.ToLocalTime().ToString("d MMMM yyyy, HH:mm", En);
    static string Hours(double h) => h < 1 ? $"{h * 60:0} minutes" : $"{h.ToString("0.0", En)} hours";
    static string Times(int n) => n == 1 ? "once" : n == 2 ? "twice" : $"{n} times";
    static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
}
