namespace SoundMonitor.Core.Learning;

/// <summary>A place and a time of day where something has been happening again and again.</summary>
/// <param name="Days">On how many different days.</param>
/// <param name="Weekdays">The days of the week, when at least 80% of the alarms fall on one to three of them.</param>
public sealed record Patrol(Pt At, int FromHour, int ToHour, int Alarms, int Days, IReadOnlyList<DayOfWeek> Weekdays, SoundClass Mostly);

/// <summary>The advice checked on the past: every week it is made only from earlier alarms.</summary>
/// <param name="ByChance">How many would be met by going to as many random places at random hours.</param>
public sealed record PatrolCheck(int Alarms, int Met, double ByChance);

public static class Patrols
{
    public const double RadiusM = 400;
    public const int HoursLong = 3;
    const int Most = 3, LeastAlarms = 3, LeastDays = 3, MemoryDays = 84;

    /// <summary>Leaves out false alarms, and unanswered ones where earlier answers say that such alarms are mostly false.</summary>
    public static List<Experience> Worth(IReadOnlyList<Experience> alarms) =>
        [.. alarms.Where(e => e.Answer == Answer.Real || e.Answer == Answer.None && (Judge.Of(e, alarms) is var c && (!c.Known || c.P >= 0.4)))];

    /// <param name="alarms">Alarms that matter. False ones are left out here.</param>
    public static List<Patrol> Suggest(IEnumerable<Experience> alarms, DateTime now)
    {
        var left = alarms.Where(e => e.Answer != Answer.False && e.At <= now && (now - e.At).TotalDays <= MemoryDays).ToList();
        var res = new List<Patrol>();
        while (res.Count < Most)
        {
            List<Experience>? best = null;
            var from = 0;
            foreach (var c in left)
                for (var k = 0; k < HoursLong; k++)
                {
                    var h = (c.At.Hour - k + 24) % 24;
                    var near = left.Where(e => e.Place.To(c.Place) <= RadiusM && InHours(e.At, h)).ToList();
                    if (near.Count <= (best?.Count ?? 0) || Days(near) < LeastDays) continue;
                    (best, from) = (near, h);
                }
            if (best is null || best.Count < LeastAlarms) break;
            res.Add(new(new(best.Average(e => e.Place.X), best.Average(e => e.Place.Y)), from, (from + HoursLong) % 24, best.Count, Days(best),
                Weekdays(best), best.GroupBy(e => e.Class).MaxBy(g => g.Count())!.Key));
            left = [.. left.Except(best)];
        }
        return res;
    }

    static int Days(List<Experience> e) => e.Select(x => x.At.Date).Distinct().Count();
    static bool InHours(DateTime t, int from) => (t.Hour - from + 24) % 24 < HoursLong;

    static DayOfWeek[] Weekdays(List<Experience> e)
    {
        var top = new List<DayOfWeek>();
        var n = 0;
        foreach (var g in e.GroupBy(x => x.At.DayOfWeek).OrderByDescending(g => g.Count()).Take(3))
        {
            top.Add(g.Key);
            n += g.Count();
            if (n * 5 >= e.Count * 4) return [.. top.OrderBy(d => ((int)d + 6) % 7)];
        }
        return [];
    }

    /// <summary>Going there every day at the suggested hours, how many of the following week's alarms would somebody be near?</summary>
    public static PatrolCheck Check(IReadOnlyList<Experience> alarms, double zoneHalf)
    {
        var all = alarms.Where(e => e.Answer != Answer.False).OrderBy(e => e.At).ToList();
        int n = 0, met = 0;
        double chance = 0;
        if (all.Count > 0)
            for (var week = all[0].At.Date.AddDays(14); week <= all[^1].At; week = week.AddDays(7))
            {
                var next = all.Where(e => e.At >= week && e.At < week.AddDays(7)).ToList();
                var plan = Suggest(all.Where(e => e.At < week), week);
                n += next.Count;
                met += next.Count(e => plan.Any(p => p.At.To(e.Place) <= RadiusM && InHours(e.At, p.FromHour)));
                chance += next.Count * plan.Count * Math.Min(1, Math.PI * RadiusM * RadiusM / (4 * zoneHalf * zoneHalf)) * HoursLong / 24;
            }
        return new(n, met, chance);
    }
}
