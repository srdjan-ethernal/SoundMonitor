using SoundMonitor.Core.Recognition;

namespace SoundMonitor.Core.Field;

/// <summary>One sound found in the recordings without the log.</summary>
/// <param name="Recorders">The most recorders that heard it at once.</param>
/// <param name="LoudestUtc">Start of the clip in which it was the loudest.</param>
/// <param name="Model">What the model heard at the loudest moment, or null without the model.</param>
/// <param name="Logged">The sound from the log at the same time, if any. Used only for checking.</param>
public sealed record Find(DateTime FromUtc, DateTime ToUtc, SoundClass Class, Trust Trust, Fix? Fix, int Recorders, string Loudest, DateTime LoudestUtc, Scores? Model, Source? Logged);

/// <param name="Hours">Time in which at least three recorders were running.</param>
/// <param name="LoggedAll">Sounds in the log within that time.</param>
/// <param name="LoggedFound">How many of them are among the finds.</param>
public sealed record SurveyResult(IReadOnlyList<Find> Finds, double Hours, int LoggedAll, int LoggedFound);

/// <summary>
/// Goes through everything that was recorded and lists what was heard, when and where. The rules look for sounds, the model gives
/// a second opinion, and the location comes from the same calculation as elsewhere.
/// </summary>
public static class Survey
{
    public const double ClipS = 14;
    const double Hop = 10, QuietS = 4, QuietEvery = 30, QuietAround = 900;
    /// <summary>Louder than ordinary noise by this much: worth asking the model even if the rules heard nothing.</summary>
    const double AskDb = 2;
    /// <summary>The model listens only to the loudest recorders: the others add time, not certainty.</summary>
    const int Ask = 3;

    sealed record Moment(double At, SoundClass Class, Trust Trust, List<SensorReport> Reports, double Loud, string Loudest, Fix? Fix, Scores? Model);

    public static SurveyResult Run(Trial trial, Recognizer? ears, double tempC, Action<double>? progress = null, CancellationToken ct = default)
    {
        var net = trial.Recorders.Where(r => r.InNetwork).ToList();
        var start = net.Min(r => r.Files.Min(f => f.StartUtc));
        var total = (net.Max(r => r.Files.Max(f => f.EndUtc)) - start).TotalSeconds;
        var pipe = new Pipeline(trial.Terrain());
        var sensors = net.Select(r => new Sensor(r.Id, r.At)).ToList();

        var quiet = net.AsParallel().AsOrdered().WithCancellation(ct).Select(r => new Quiet(r, start, total)).ToList();
        progress?.Invoke(0.05);

        var moments = new List<Moment>();
        double heardS = 0;
        for (var t = 0.0; t + ClipS <= total; t += Hop)
        {
            ct.ThrowIfCancellationRequested();
            var from = start.AddSeconds(t);
            var got = net.Select((r, i) => (R: r, Q: quiet[i])).AsParallel().AsOrdered()
                .Select(x => (x.R, Clip: x.R.Read(from, ClipS), Quiet: x.Q.At(t))).Where(x => x.Clip is not null && x.Quiet is not null)
                .Select(x => (x.R, Clip: x.Clip!, Quiet: x.Quiet!, Over: Db(Loudest(x.Clip!) / Power(x.Quiet!)), Report: Detector.Listen(x.R.Id, x.Clip!, x.Quiet!))).ToList();
            progress?.Invoke(0.05 + 0.95 * t / total);
            if (got.Count < 3) continue;
            heardS += Hop;

            var reports = got.Select(g => g.Report).OfType<SensorReport>().ToList();
            var loud = got.MaxBy(g => g.Over);
            if (reports.Count == 0 && loud.Over < AskDb) continue;
            SoundClass? rules = reports.Count == 0 ? null : Pipeline.Vote(reports).Class;
            var model = ears is null ? null : Scores.Join([.. got.OrderByDescending(g => g.Over).Take(Ask)
                .Select(g => g.R.Read(from, ClipS, Recognizer.Rate)).OfType<float[]>().Select(ears.Listen)]);
            var trust = Together.Of(rules, model);
            if (rules is null && trust != Trust.MaybeChainsaw) continue;
            var cls = trust == Trust.MaybeChainsaw ? SoundClass.Chainsaw : rules!.Value;
            var fix = Long(cls) ? Engine(pipe, [.. got.Select(g => (g.R, g.Clip, g.Quiet))], cls, tempC) : pipe.ByOnsets(cls, reports, sensors, tempC);
            moments.Add(new(t, cls, trust, reports, loud.Over, loud.R.Id, fix, model));
        }

        var finds = Join(moments).Select(g =>
        {
            var (cls, trust) = Decide(g);
            DateTime a = start.AddSeconds(g[0].At), b = start.AddSeconds(g[^1].At + ClipS);
            var logged = trial.Sources.Where(s => s.Kind is not (SourceKind.Silence or SourceKind.ClockCheck) && s.StartUtc < b && s.StartUtc.AddSeconds(s.Seconds) > a)
                .MaxBy(s => (Min(b, s.StartUtc.AddSeconds(s.Seconds)) - Max(a, s.StartUtc)).TotalSeconds);
            var top = g.MaxBy(m => m.Loud)!;
            return new Find(a, b, cls, trust, Best(g), g.Max(m => m.Reports.Count), top.Loudest, start.AddSeconds(top.At), top.Model, logged);
        }).ToList();
        progress?.Invoke(1);
        var log = trial.Sources.Where(s => s.Kind is not (SourceKind.Silence or SourceKind.ClockCheck)
            && s.StartUtc >= start && s.StartUtc < start.AddSeconds(total)).ToList();
        return new(finds, heardS / 3600, log.Count, log.Count(s => finds.Any(f => f.FromUtc < s.StartUtc.AddSeconds(s.Seconds) && f.ToUtc > s.StartUtc)));
    }

    /// <summary>
    /// The same sound falls into neighbouring clips. An engine that stops for less than half a minute is still the same one,
    /// unless it is clearly in another place.
    /// </summary>
    static List<List<Moment>> Join(List<Moment> all)
    {
        var res = new List<List<Moment>>();
        foreach (var m in all)
        {
            var near = res.Where(g => Long(g[^1].Class) == Long(m.Class) && m.At - g[^1].At <= (Long(m.Class) ? ClipS + 20 : Hop + 1))
                .Select(g => (G: g, Fix: Best(g))).Where(x => x.Fix is null || m.Fix is null || !Long(m.Class) || x.Fix.At.To(m.Fix.At) <= 100 + x.Fix.RadiusM + m.Fix.RadiusM)
                .OrderByDescending(x => x.G[^1].At).FirstOrDefault().G;
            if (near is null) res.Add([m]); else near.Add(m);
        }
        return res;
    }

    /// <summary>The place with the smallest circle.</summary>
    static Fix? Best(List<Moment> g) => g.Select(m => m.Fix).OfType<Fix>().MinBy(f => f.RadiusM);

    static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
    static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    static bool Long(SoundClass c) => c is SoundClass.Chainsaw or SoundClass.Vehicle;

    static (SoundClass, Trust) Decide(List<Moment> g)
    {
        if (g.Any(m => m.Trust == Trust.Confirmed)) return (SoundClass.Chainsaw, Trust.Confirmed);
        if (g.Any(m => m.Trust == Trust.MaybeChainsaw)) return (SoundClass.Chainsaw, Trust.MaybeChainsaw);
        var cls = g.GroupBy(m => m.Class).MaxBy(k => k.Sum(m => Math.Max(1, m.Loud)))!.Key;
        return (cls, g.Where(m => m.Class == cls).Select(m => m.Trust).Order().First());
    }

    static Fix? Engine(Pipeline pipe, List<(Recorder R, float[] Clip, float[] Quiet)> got, SoundClass cls, double tempC)
    {
        var level = new Dictionary<string, double>();
        foreach (var (r, clip, quiet) in got)
        {
            double noise = Power(quiet), extra = Power(clip) - noise;
            if (extra > 0.26 * noise) level[r.Id] = Db(extra);
        }
        return level.Count == 0 ? null
            : pipe.ByClips(cls, [.. got.Select(g => new Sensor(g.R.Id, g.R.At))], [.. got.Select(g => g.Clip)], level.MaxBy(l => l.Value).Key, level, tempC).Fix;
    }

    /// <summary>
    /// What ordinary noise is on one recorder around a given time: a quiet moment from a quarter of an hour before and after.
    /// The median would not do, because a chainsaw may run for most of that time.
    /// </summary>
    sealed class Quiet
    {
        readonly Recorder _r;
        readonly DateTime _start;
        readonly List<(double At, double P)> _all = [];
        double _last = double.NaN;
        float[]? _clip;

        public Quiet(Recorder r, DateTime start, double total)
        {
            (_r, _start) = (r, start);
            for (var t = 0.0; t + QuietS <= total; t += QuietEvery)
                if (r.Read(start.AddSeconds(t), QuietS) is { } x) _all.Add((t, Power(x)));
        }

        public float[]? At(double t)
        {
            var near = _all.Where(q => Math.Abs(q.At - t) <= QuietAround).OrderBy(q => q.P).ToList();
            if (near.Count == 0) return null;
            var at = near[near.Count / 5].At;
            if (at != _last) (_last, _clip) = (at, _r.Read(_start.AddSeconds(at), QuietS));
            return _clip;
        }
    }

    /// <summary>The loudest second, so that a short sound is not lost in the average.</summary>
    static double Loudest(float[] x) => Enumerable.Range(0, x.Length / Synth.Rate).Max(s => Power(x.AsSpan(s * Synth.Rate, Synth.Rate)));

    static double Power(ReadOnlySpan<float> x)
    {
        double s = 0;
        foreach (var v in x) s += (double)v * v;
        return Math.Max(1e-14, s / x.Length);
    }

    static double Db(double p) => 10 * Math.Log10(p);
}
