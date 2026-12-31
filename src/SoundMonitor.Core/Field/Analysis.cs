namespace SoundMonitor.Core.Field;

/// <summary>One source from the log and what the system found.</summary>
public sealed record RunResult(Source Source, int Recorders, SoundClass? Heard, Fix? Fix, double? ErrorM, double? SpreadMs, string? Note);
/// <summary>A pair of recorders: how far the source is above the noise on the quieter one, and whether the delay was found correctly.</summary>
public sealed record PairResult(string Source, string Recorder, double DistanceM, double SnrDb, bool Measured, bool Match);
public sealed record MatchBin(int FromDb, int Pairs, int Matches);
public sealed record FalseAlarm(DateTime AtUtc, SoundClass Class, int Recorders);

public enum Verdict { NotMeasured, Go, Denser, Stop }
public sealed record Criterion(string Name, string Value, Verdict Verdict);

public sealed record Report(IReadOnlyList<RunResult> Runs, IReadOnlyList<PairResult> Pairs, IReadOnlyList<MatchBin> Bins, double? LossDbPerKm,
    double SilenceHours, IReadOnlyList<FalseAlarm> FalseAlarms, IReadOnlyList<Criterion> Criteria, Verdict Overall, int Graded);

/// <summary>Processes a trial. The true location is used only for grading, never for the calculation.</summary>
public static class Analysis
{
    const double ClipS = 14;
    public const int NeededRuns = 15;

    public static Report Run(Trial trial, Action<double>? progress = null, CancellationToken ct = default)
    {
        var pipe = new Pipeline(trial.Terrain());
        var net = trial.Recorders.Where(r => r.InNetwork).ToList();
        var runs = new List<RunResult>();
        var levels = new List<(Source S, string Rec, double Dist, double? Level, double Noise, bool? Match)>();
        var alarms = new List<FalseAlarm>();
        double hours = 0, total = trial.Sources.Sum(Cost), done = 0;

        foreach (var s in trial.Sources)
        {
            ct.ThrowIfCancellationRequested();
            var before = done;
            switch (s.Kind)
            {
                case SourceKind.Silence:
                    var (h, a) = Scan(pipe, net, s, p => progress?.Invoke((before + p * Cost(s)) / total), ct);
                    hours += h; alarms.AddRange(a);
                    runs.Add(new(s, net.Count, null, null, null, null, h == 0 ? "There are no recordings for this time." : $"False alarms: {a.Count} in {h:0.00} h"));
                    break;
                case SourceKind.ClockCheck: runs.Add(Clock([.. trial.Recorders], s)); break;
                case SourceKind.Chainsaw or SourceKind.Vehicle: runs.Add(Engine(pipe, net, s, levels)); break;
                default: runs.Add(Impulse(pipe, net, s)); break;
            }
            done += Cost(s);
            progress?.Invoke(done / total);
        }

        var saws = levels.Where(l => l.S.Kind == SourceKind.Chainsaw).ToList();
        var (loss, pairs) = Pairs(saws);
        var bins = pairs.GroupBy(p => (int)Math.Floor(p.SnrDb / 4) * 4).OrderByDescending(g => g.Key)
            .Select(g => new MatchBin(g.Key, g.Count(), g.Count(p => p.Match))).ToList();
        var graded = runs.Where(r => r.Source is { Kind: SourceKind.Chainsaw, Graded: true, At: not null }).ToList();
        // a location that is far off counts wherever the chainsaw was, also outside the square
        var far = runs.Count(r => r.Source is { Kind: SourceKind.Chainsaw, At: not null } && r.ErrorM > 300);
        var criteria = Judge(graded, bins, far);
        // the weakest grade decides; while something is not measured, there is no final grade
        var overall = criteria.Any(c => c.Verdict == Verdict.NotMeasured) ? Verdict.NotMeasured : criteria.Max(c => c.Verdict);
        return new(runs, pairs, bins, loss, hours, alarms, criteria, overall, graded.Count);
    }

    static double Cost(Source s) => s.Kind == SourceKind.Silence ? Math.Max(1, s.Seconds / 10) : 3;

    // ---- chainsaw and vehicle ----

    static RunResult Engine(Pipeline pipe, List<Recorder> net, Source s, List<(Source, string, double, double?, double, bool?)> levels)
    {
        // a clip from the middle, so an error of a few seconds in the logged time does not matter
        var len = Math.Min(ClipS, s.Seconds - 2);
        if (len < 5) return new(s, 0, null, null, null, null, "The sound is too short, at least 7 seconds are needed.");
        var got = Read(net, s, s.StartUtc.AddSeconds((s.Seconds - len) / 2), len);
        if (got.Count < 3) return new(s, got.Count, null, null, null, null, "Too few recorders were running at that time.");

        var cls = s.Kind == SourceKind.Vehicle ? SoundClass.Vehicle : SoundClass.Chainsaw;
        var power = got.Select(g => (Noise: Power(g.Quiet), Extra: Power(g.Clip) - Power(g.Quiet))).ToList();
        // less than one decibel above the noise, the level cannot be told apart from a random change in the noise
        var level = got.Select((g, i) => power[i].Extra > 0.26 * power[i].Noise ? 10 * Math.Log10(power[i].Extra) : (double?)null).ToList();
        var heard = Heard(got);
        if (level.All(l => l is null))
        {
            foreach (var (g, i) in got.Select((g, i) => (g, i))) if (s.At is { } p) levels.Add((s, g.R.Id, p.To(g.R.At), null, Db(power[i].Noise), null));
            return new(s, got.Count, heard, null, null, null, "The sound does not stand out from the noise on any recorder.");
        }

        var loud = Enumerable.Range(0, got.Count).MaxBy(i => level[i] ?? double.NegativeInfinity);
        var sensors = got.Select(g => new Sensor(g.R.Id, g.R.At)).ToList();
        var (fix, delays) = pipe.ByClips(cls, sensors, [.. got.Select(g => g.Clip)], sensors[loud].Id,
            Enumerable.Range(0, got.Count).Where(i => level[i] is not null).ToDictionary(i => sensors[i].Id, i => level[i]!.Value), s.TempC);

        if (s.At is { } at)
        {
            var c = Acoustics.SpeedOfSound(s.TempC);
            double D(int i) => Acoustics.Distance(pipe.Terrain, at, sensors[i].At);
            for (var i = 0; i < got.Count; i++)
            {
                var want = (D(i) - D(loud)) / c;
                bool? ok = i == loud ? null : delays[sensors[i].Id].Any(o => Math.Abs(o.At - want) < 0.03 + 0.015 * (D(i) + D(loud)) / c);
                levels.Add((s, sensors[i].Id, D(i), level[i], Db(power[i].Noise), ok));
            }
        }
        return new(s, got.Count, heard, fix, Error(fix, s), null, fix is null ? "The location is ambiguous." : null);
    }

    /// <summary>
    /// The loss is computed from recordings where the level can be measured. Where the chainsaw is quieter than the noise, its level is estimated from that loss.
    /// </summary>
    static (double? Loss, List<PairResult>) Pairs(List<(Source S, string Rec, double Dist, double? Level, double Noise, bool? Match)> all)
    {
        static double Y((Source, string, double Dist, double? Level, double, bool?) l) => l.Level!.Value + 20 * Math.Log10(Math.Max(1, l.Dist));
        double sxy = 0, sxx = 0;
        var n = 0;
        foreach (var g in all.Where(l => l.Level is not null).GroupBy(l => l.S))
        {
            if (g.Count() < 2) continue;
            double mx = g.Average(l => l.Dist), my = g.Average(Y);
            foreach (var l in g) { sxy += (l.Dist - mx) * (Y(l) - my); sxx += (l.Dist - mx) * (l.Dist - mx); n++; }
        }
        double? loss = n >= 10 && sxx > 0 ? -1000 * sxy / sxx : null;

        var res = new List<PairResult>();
        foreach (var g in all.GroupBy(l => l.S))
        {
            var known = g.Where(l => l.Level is not null).ToList();
            foreach (var l in g.Where(l => l.Match is not null))
            {
                double? level = l.Level;
                if (level is null && loss is { } a && known.Count > 0)
                    level = known.Average(k => Y(k) + a * k.Dist / 1000) - 20 * Math.Log10(Math.Max(1, l.Dist)) - a * l.Dist / 1000;
                if (level is { } v) res.Add(new(l.S.No, l.Rec, l.Dist, v - l.Noise, l.Level is not null, l.Match!.Value));
            }
        }
        return (loss, res);
    }

    // ---- gunshot, firecrackers, clap ----

    static RunResult Impulse(Pipeline pipe, List<Recorder> net, Source s)
    {
        var got = Read(net, s, s.StartUtc.AddSeconds(-4), ClipS);
        if (got.Count < 3) return new(s, got.Count, null, null, null, null, "Too few recorders were running at that time.");
        var reports = Reports(got);
        if (reports.Count == 0) return new(s, got.Count, null, null, null, null, "No recorder heard the sound.");
        var cls = s.Kind == SourceKind.Firecrackers ? SoundClass.Firecrackers : SoundClass.Gunshot;
        var fix = pipe.ByOnsets(cls, reports, [.. got.Select(g => new Sensor(g.R.Id, g.R.At))], s.TempC);
        return new(s, got.Count, Pipeline.Vote(reports).Class, fix, Error(fix, s), null, fix is null ? "The location is ambiguous." : null);
    }

    /// <summary>All recorders are in the same place, so the same sound must reach them at the same time.</summary>
    static RunResult Clock(List<Recorder> net, Source s)
    {
        var got = Read(net, s, s.StartUtc.AddSeconds(-4), ClipS);
        var at = Reports(got).Where(r => r.Onsets.Length > 0).Select(r => r.Onsets.MaxBy(o => o.Strength).At).ToList();
        if (at.Count < 2) return new(s, got.Count, null, null, null, null, "The sound was not found on at least two recorders.");
        var ms = 1000 * (at.Max() - at.Min());
        return new(s, at.Count, null, null, null, ms, ms <= 1 ? "The clocks agree." : "The difference is more than 1 ms. Do not go into the field until the cause is found.");
    }

    // ---- false alarms ----

    static (double Hours, List<FalseAlarm>) Scan(Pipeline pipe, List<Recorder> net, Source s, Action<double> progress, CancellationToken ct)
    {
        var res = new List<FalseAlarm>();
        var past = net.ToDictionary(r => r.Id, _ => new Queue<(double P, float[] Clip)>());
        const double hop = 10;
        double heardS = 0;
        for (var t = 0.0; t + ClipS <= s.Seconds; t += hop)
        {
            ct.ThrowIfCancellationRequested();
            var from = s.StartUtc.AddSeconds(t);
            var got = net.AsParallel().AsOrdered().Select(r => (R: r, Clip: r.Read(from, ClipS))).Where(g => g.Clip is not null)
                .Select(g =>
                {
                    // ordinary noise: the median by level over the last ten minutes or so
                    var q = past[g.R.Id];
                    var part = g.Clip!.AsSpan(0, 4 * Synth.Rate).ToArray();
                    if (q.Count == 0) q.Enqueue((Power(part), part));
                    var quiet = q.OrderBy(v => v.P).ElementAt(q.Count / 2).Clip;
                    q.Enqueue((Power(part), part));
                    if (q.Count > 60) q.Dequeue();
                    return (g.R, Clip: g.Clip!, Quiet: quiet);
                }).ToList();
            if (got.Count > 0) heardS += hop;
            var reports = Reports(got);
            if (reports.Count > 0)
            {
                var cls = Pipeline.Vote(reports).Class;
                // the same event also falls into neighbouring clips
                if (!res.Any(r => r.Class == cls && (from - r.AtUtc).TotalSeconds < 30)) res.Add(new(from, cls, reports.Count));
            }
            progress(t / s.Seconds);
        }
        return (heardS / 3600, res);
    }

    // ---- grading by the trial plan ----

    static List<Criterion> Judge(List<RunResult> graded, List<MatchBin> bins, int far)
    {
        var list = new List<Criterion>();
        // the quietest band where at least half match, along with every louder one
        double? quietest = null;
        var failed = false;
        foreach (var b in bins.Where(b => b.Pairs >= 3)) { if (b.Matches * 2 < b.Pairs) { failed = true; break; } quietest = b.FromDb + 2; }
        var enough = bins.Any(b => b.Pairs >= 3);
        list.Add(new("Quietest chainsaw that still matches, relative to noise",
            quietest is { } q ? (q < 0 ? $"about {-q:0} dB quieter" : $"about {q:0} dB louder") + (failed || q <= -5 ? "" : ", nothing quieter was tried") : enough ? "no match" : "not measured",
            quietest is { } z ? (z <= -5 ? Verdict.Go : !failed ? Verdict.NotMeasured : z < 3 ? Verdict.Denser : Verdict.Stop) : enough ? Verdict.Stop : Verdict.NotMeasured));

        var n = graded.Count;
        if (n == 0)
        {
            foreach (var name in new[] { "Located, inside the square", "Median error", "Wrong by more than 300 m, anywhere" })
                list.Add(new(name, "not measured", Verdict.NotMeasured));
            return list;
        }
        var err = graded.Where(g => g.ErrorM is not null).Select(g => g.ErrorM!.Value).Order().ToList();
        // the plan says 11 and 7 of 15; for another number of recordings the same share applies
        list.Add(new("Located, inside the square", $"{err.Count} of {n}",
            err.Count * 15 >= 11 * n ? Verdict.Go : err.Count * 15 >= 7 * n ? Verdict.Denser : Verdict.Stop));
        if (err.Count == 0) list.Add(new("Median error", "nothing was located", Verdict.Stop));
        else
        {
            var med = (err[(err.Count - 1) / 2] + err[err.Count / 2]) / 2;
            list.Add(new("Median error", $"{med:0} m", med <= 30 ? Verdict.Go : med <= 75 ? Verdict.Denser : Verdict.Stop));
        }
        list.Add(new("Wrong by more than 300 m, anywhere", far == 0 ? "none" : far.ToString(), far == 0 ? Verdict.Go : far == 1 ? Verdict.Denser : Verdict.Stop));
        return list;
    }

    // ---- shared ----

    /// <summary>A clip of the sound and a clip of the quiet before it, for recorders that have both.</summary>
    static List<(Recorder R, float[] Clip, float[] Quiet)> Read(List<Recorder> net, Source s, DateTime from, double len) =>
        [.. net.AsParallel().AsOrdered().Select(r => (R: r, Clip: r.Read(from, len), Quiet: r.Read(s.StartUtc.AddSeconds(-16), 10)))
            .Where(g => g.Clip is not null && g.Quiet is not null).Select(g => (g.R, g.Clip!, g.Quiet!))];

    static List<SensorReport> Reports(List<(Recorder R, float[] Clip, float[] Quiet)> got) =>
        [.. got.AsParallel().AsOrdered().Select(g => Detector.Listen(g.R.Id, g.Clip, g.Quiet)).OfType<SensorReport>()];

    static SoundClass? Heard(List<(Recorder, float[], float[])> got)
    {
        var r = Reports(got);
        return r.Count == 0 ? null : Pipeline.Vote(r).Class;
    }

    static double? Error(Fix? fix, Source s) => fix is not null && s.At is { } p ? fix.At.To(p) : null;
    static double Power(float[] x) => Math.Max(1e-14, x.Average(v => (double)v * v));
    static double Db(double p) => 10 * Math.Log10(p);
}
