using SoundMonitor.Core;
using SoundMonitor.Core.Learning;

namespace SoundMonitor.Web;

/// <param name="Why">The reasons, in the order in which they matter.</param>
public sealed record ToDo(Alarm Lead, Incident Incident, Chance Chance, IReadOnlyList<string> Why);

public sealed record Advice(IReadOnlyList<ToDo> First, IReadOnlyList<Patrol> Patrols, IReadOnlyList<SensorCheck> Sensors,
    ChanceCheck Chances, PatrolCheck Rounds, int Alarms, int Answered, int Corrected, bool MadeUp);

/// <summary>
/// Turns the learned estimates into advice. It only orders and explains: it never hides an alarm, never changes its urgency,
/// and an urgent alarm always stands before one that is not.
/// </summary>
public static class Advisor
{
    static readonly TimeSpan Recent = TimeSpan.FromHours(12);

    public static Experience ToExperience(this Alarm a, Site s) => new(a.Id, a.At, a.Outcome.Class,
        a.Outcome.Fix?.At ?? s.Sensors.FirstOrDefault(x => x.Id == a.Outcome.NearestSensor)?.At ?? new(0, 0),
        a.Outcome.Fix?.RadiusM ?? 400, a.Outcome.Fix is not null,
        a.State switch { AlarmState.Confirmed => Answer.Real, AlarmState.False => Answer.False, _ => Answer.None }, a.Outcome.Reports);

    public static Advice For(Watch w, IReadOnlyList<Alarm> alarms, DateTime now)
    {
        var site = w.Site;
        var past = alarms.Select(a => a.ToExperience(site)).ToList();
        var byId = alarms.ToDictionary(a => a.Id);
        bool Matters(Alarm a) => a.Priority != Priority.Info;
        var matter = past.Where(e => Matters(byId[e.Id])).ToList();

        var first = Incidents.Group(matter.Where(e => now - e.At < Recent && e.Answer != Answer.False && !byId[e.Id].MadeUp)).Select(i =>
        {
            var open = i.Alarms.Select(e => byId[e.Id]).Where(a => a.State is AlarmState.New or AlarmState.Going).ToList();
            if (open.Count == 0) return null;
            var lead = open.OrderBy(a => a.Priority).ThenByDescending(a => a.At).First();
            var c = Judge.Of(lead.ToExperience(site), past);
            return new ToDo(lead, i, c, Why(lead, i, c, site, byId));
        }).OfType<ToDo>().OrderBy(t => t.Lead.Priority).ThenByDescending(t => t.Chance.P * (1 + 0.25 * Math.Min(3, t.Incident.Alarms.Count - 1)))
            .ThenByDescending(t => t.Lead.At).ToList();

        var worth = Patrols.Worth(matter);
        // an old answer says nothing about a sensor that was repaired or moved since
        var lately = past.Where(e => (now - e.At).TotalDays <= SensorHealth.Days);
        return new(first, Patrols.Suggest(worth, now), SensorHealth.Check(w.Pipeline.Terrain, site.Sensors, lately),
            Judge.Check(past), Patrols.Check(worth, site.ZoneHalf),
            past.Count, past.Count(e => e.Answer != Answer.None), alarms.Count(a => a.Was is { } was && was != a.Outcome.Class), alarms.Any(a => a.MadeUp));
    }

    static List<string> Why(Alarm a, Incident i, Chance c, Site s, Dictionary<int, Alarm> byId)
    {
        var why = new List<string>();
        var n = i.Alarms.Count;
        if (n > 1)
        {
            var kinds = i.Alarms.GroupBy(e => e.Class).Select(g => $"{g.Count()} × {g.Key.Name().ToLower()}");
            why.Add($"{n} alarms in {Math.Max(1, Math.Ceiling((i.Last.At - i.Alarms[0].At).TotalMinutes)):0} min belong together: {string.Join(", ", kinds)}.");
        }
        if (i.MovedM is { } m) why.Add($"The sound moved {Words.M(m)} to the {i.MovedTo}.");
        why.Add(c.Known ? $"{c.Real} of {c.Real + c.False} similar alarms nearby at this time of day {(c.Real == 1 ? "was" : "were")} real."
            : "No team has answered a similar alarm here yet, so this is a guess from the type of sound.");
        if (a.Outcome.Confidence < 0.6) why.Add($"The type is uncertain ({Words.Pct(a.Outcome.Confidence)}).");
        if (a.Outcome.Fix is null) why.Add("There is no exact location.");
        return why;
    }

    public static string Hours(this Patrol p) => $"{p.FromHour:00}:00–{p.ToHour:00}:00";
    public static string DayNames(this Patrol p) => p.Weekdays.Count == 0 ? "any day" : "mostly " + string.Join(", ", p.Weekdays);
}
