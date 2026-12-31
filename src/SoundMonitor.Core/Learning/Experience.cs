namespace SoundMonitor.Core.Learning;

public enum Answer { None, Real, False }

/// <summary>One past alarm and what the team found there. This is all that the advice learns from.</summary>
/// <param name="Place">The computed place, or the loudest sensor when there was no exact location.</param>
public sealed record Experience(int Id, DateTime At, SoundClass Class, Pt Place, double RadiusM, bool Located, Answer Answer,
    IReadOnlyList<SensorReport> Reports);

/// <summary>How likely an alarm is real, and the answers behind it.</summary>
/// <param name="Real">Similar alarms that a team confirmed.</param>
/// <param name="False">Similar alarms that were false.</param>
public sealed record Chance(double P, int Real, int False)
{
    public bool Known => Real + False > 0;
}

/// <summary>The estimates checked on the past: each one uses only the answers that came before it.</summary>
/// <param name="RightByType">The same without places and times, only from how often this type of sound was real.</param>
public sealed record ChanceCheck(int Alarms, int Right, int RightByType);

/// <summary>
/// Learns from the teams' answers. An alarm is compared with earlier ones of the same type; those nearby, at a similar hour
/// and recent count more. With few answers the estimate stays close to what is usual for the type.
/// </summary>
public static class Judge
{
    const double NearM = 300, Hours = 2, HalfLifeDays = 180, PriorAnswers = 2, SimilarFrom = 0.3;

    public static Chance Of(Experience e, IEnumerable<Experience> past)
    {
        double real = 0, all = 0, typeReal = 0, typeAll = 0;
        int nReal = 0, nFalse = 0;
        foreach (var p in past)
        {
            if (p.Id == e.Id || p.Answer == Answer.None || p.Class != e.Class || p.At > e.At) continue;
            var age = Math.Pow(0.5, (e.At - p.At).TotalDays / HalfLifeDays);
            var yes = p.Answer == Answer.Real;
            typeAll += age; if (yes) typeReal += age;
            var like = Alike(e, p);
            var w = like * age;
            all += w; if (yes) real += w;
            if (like < SimilarFrom) continue;
            if (yes) nReal++; else nFalse++;
        }
        var usual = (typeReal + 1) / (typeAll + 2);
        return new((real + PriorAnswers * usual) / (all + PriorAnswers), nReal, nFalse);
    }

    /// <summary>1 for the same place at the same hour, close to 0 for a distant place or another time of day.</summary>
    static double Alike(Experience a, Experience b)
    {
        var near = NearM + (a.Located && b.Located ? 0 : 300);
        var d = a.Place.To(b.Place) / near;
        var h = HoursApart(a.At, b.At) / Hours;
        return Math.Exp(-(d * d + h * h) / 2) * (Weekend(a.At) == Weekend(b.At) ? 1 : 0.6);
    }

    internal static double HoursApart(DateTime a, DateTime b)
    {
        var h = Math.Abs(a.TimeOfDay.TotalHours - b.TimeOfDay.TotalHours);
        return Math.Min(h, 24 - h);
    }

    static bool Weekend(DateTime d) => d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    public static ChanceCheck Check(IReadOnlyList<Experience> all)
    {
        var known = all.Where(e => e.Answer != Answer.None).OrderBy(e => e.At).ToList();
        int n = 0, right = 0, byType = 0;
        for (var i = 0; i < known.Count; i++)
        {
            var e = known[i];
            var before = known.Take(i).Where(p => p.Class == e.Class).ToList();
            if (before.Count < 3) continue; // nothing to learn from yet
            n++;
            var real = e.Answer == Answer.Real;
            if (Of(e, before).P >= 0.5 == real) right++;
            if (before.Count(p => p.Answer == Answer.Real) * 2 >= before.Count == real) byType++;
        }
        return new(n, right, byType);
    }
}
