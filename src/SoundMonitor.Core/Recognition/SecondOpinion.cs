using SoundMonitor.Core.Field;

namespace SoundMonitor.Core.Recognition;

/// <summary>What the model hears in the same clips that the rules judged.</summary>
public static class SecondOpinion
{
    const double ClipS = 14;

    /// <summary>For each logged sound, and for each false alarm by its time.</summary>
    public static (Dictionary<Source, Scores> Sources, Dictionary<FalseAlarm, Scores> Alarms) Of(Trial t, Report r, Recognizer ears,
        Action<double>? progress = null, CancellationToken ct = default)
    {
        var src = new Dictionary<Source, Scores>(ReferenceEqualityComparer.Instance);
        var al = new Dictionary<FalseAlarm, Scores>(ReferenceEqualityComparer.Instance);
        var all = t.Sources.Where(s => s.Kind is not (SourceKind.Silence or SourceKind.ClockCheck)).ToList();
        double n = all.Count + r.FalseAlarms.Count, done = 0;
        foreach (var s in all)
        {
            // the same clip as in Analysis: the middle of an engine, or the moment around a short sound
            var engine = s.Kind is SourceKind.Chainsaw or SourceKind.Vehicle;
            var len = engine ? Math.Min(ClipS, s.Seconds - 2) : ClipS;
            if (len > 0 && Best(t, engine ? s.StartUtc.AddSeconds((s.Seconds - len) / 2) : s.StartUtc.AddSeconds(-4), len, ears, ct) is { } b) src[s] = b;
            progress?.Invoke(++done / n);
        }
        foreach (var a in r.FalseAlarms)
        {
            if (Best(t, a.AtUtc, ClipS, ears, ct) is { } b) al[a] = b;
            progress?.Invoke(++done / n);
        }
        return (src, al);
    }

    /// <summary>The recorder on which the model is most certain.</summary>
    static Scores? Best(Trial t, DateTime from, double seconds, Recognizer ears, CancellationToken ct)
    {
        Scores? best = null;
        foreach (var r in t.Recorders.Where(r => r.InNetwork))
        {
            ct.ThrowIfCancellationRequested();
            if (r.Read(from, seconds, Recognizer.Rate) is not { } x) continue;
            var s = ears.Listen(x);
            if (best is null || s.ByClass.Values.Max() > best.ByClass.Values.Max()) best = s;
        }
        return best;
    }
}
