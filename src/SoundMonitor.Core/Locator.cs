namespace SoundMonitor.Core;

public sealed record Sensor(string Id, Pt At);

/// <summary>Location estimate. Radius: the circle that contains the source with about 90% probability, by calculation.</summary>
public sealed record Fix(Pt At, double RadiusM, int SensorsUsed);

/// <summary>Computes the location from differences in arrival time.</summary>
public sealed class Locator(Terrain terrain)
{
    /// <summary>Timing error: a small constant, plus 1% of the path for wind and temperature we do not know.</summary>
    static double Sigma(double dist, double c) => Math.Sqrt(0.006 * 0.006 + Math.Pow(0.010 * dist / c, 2));

    /// <summary>What each sensor heard. Silent are the working sensors that heard nothing.</summary>
    public Fix? ByTime(IReadOnlyList<(Sensor S, Onset[] Onsets, double? LevelDb)> heard, double tempC, IReadOnlyList<Sensor>? silent = null)
    {
        heard = [.. heard.Where(h => h.Onsets.Length > 0)];
        if (heard.Count < 3) return null;
        var c = Acoustics.SpeedOfSound(tempC);

        // a small network (e.g. 100 m on a meadow) needs a proportionally finer search; from 500 m up nothing changes
        var span = heard.Max(a => heard.Max(b => a.S.At.To(b.S.At)));
        var unit = Math.Clamp(span / 500, 0.1, 1);

        // 1) coarse grid: for every point, find the moment that agrees with the most sensors
        var coarse = new List<(double Score, Pt P)>();
        var step = 100 * unit;
        for (var x = -terrain.Half; x <= terrain.Half; x += step)
            for (var y = -terrain.Half; y <= terrain.Half; y += step)
            {
                var p = new Pt(x, y);
                coarse.Add((Score(heard, p, c, 0.11 * unit).Score - Implausible(heard, silent, p), p));
            }
        // best points, but spread apart, so that other possible places are seen too
        var seeds = new List<Pt>();
        foreach (var (_, p) in coarse.OrderByDescending(b => b.Score))
        {
            if (seeds.All(s => s.To(p) > 150 * unit)) seeds.Add(p);
            if (seeds.Count == 14) break;
        }

        // 2) finer grid around each
        var found = seeds.Select(s =>
        {
            (double Score, Pt P, double T0) win = (double.NegativeInfinity, default, 0);
            for (var dx = -80.0; dx <= 80; dx += 20)
                for (var dy = -80.0; dy <= 80; dy += 20)
                {
                    var p = new Pt(s.X + dx * unit, s.Y + dy * unit);
                    var (score, t0) = Score(heard, p, c, 0.03 * unit);
                    score -= Implausible(heard, silent, p);
                    if (score > win.Score) win = (score, p, t0);
                }
            return win;
        }).OrderByDescending(w => w.Score).ToList();

        // 3) if a distant place is almost equally good, do not guess
        var best = found[0];
        if (Refine(heard, best.P, best.T0, c) is not { } fix) return null;
        var apart = 300 * unit;
        var rivals = found.Skip(1).Where(f => f.P.To(best.P) > apart && f.P.To(fix.At) > apart + fix.RadiusM);
        // from a small network, farther points in the same direction look almost alike; a rival is only what stays elsewhere after refining
        if (unit < 1) rivals = rivals.Where(f => Refine(heard, f.P, f.T0, c) is { } r && r.SensorsUsed >= fix.SensorsUsed && r.At.To(fix.At) > apart + fix.RadiusM);
        var other = rivals.Select(f => f.Score).DefaultIfEmpty(double.NegativeInfinity).Max();
        if (best.Score - other < 0.25) return null;
        return fix.RadiusM > 600 ? null : fix;
    }

    /// <summary>Penalty for places that disagree with the sound level or are next to a sensor that heard nothing.</summary>
    double Implausible(IReadOnlyList<(Sensor S, Onset[] Onsets, double? LevelDb)> heard, IReadOnlyList<Sensor>? silent, Pt p)
    {
        double Source(Pt at, double level)
        {
            var r = Math.Max(20, Acoustics.Distance(terrain, p, at));
            return level + 20 * Math.Log10(r) + terrain.LossDbPerKm * r / 1000;
        }
        double sum = 0, sq = 0, max = double.NegativeInfinity;
        var n = 0;
        foreach (var h in heard)
        {
            if (h.LevelDb is not { } level) continue;
            var v = Source(h.S.At, level); n++; sum += v; sq += v * v; max = Math.Max(max, v);
        }
        if (n == 0) return 0;
        // a hill changes the level by up to 25 dB, so a wide spread is allowed
        var pen = (sq / n - sum * sum / n / n) / (2 * 11 * 11);
        var weakest = heard.Min(h => h.LevelDb)!.Value;
        foreach (var s in silent ?? [])
        {
            // how much louder than the quietest sensor this one would have to hear, even behind a hill
            var over = max - (Source(s.At, 0)) - 25 - weakest;
            if (over > 0) pen += Math.Min(1, over / 10);
        }
        return pen;
    }

    (double Score, double T0) Score(IReadOnlyList<(Sensor S, Onset[] Onsets, double? LevelDb)> heard, Pt p, double c, double tol)
    {
        Span<double> d = stackalloc double[heard.Count];
        for (var i = 0; i < heard.Count; i++) d[i] = Acoustics.Distance(terrain, p, heard[i].S.At) / c;
        double best = double.NegativeInfinity, at = 0;
        for (var i = 0; i < heard.Count; i++)
            foreach (var o in heard[i].Onsets)
            {
                var t0 = o.At - d[i];
                double score = 0;
                for (var j = 0; j < heard.Count; j++)
                {
                    double top = 0;
                    foreach (var q in heard[j].Onsets)
                    {
                        // an echo is quieter than the shot, so it counts less
                        var z = (q.At - d[j] - t0) / (tol + 0.01 * d[j]);
                        top = Math.Max(top, (0.4 + 0.6 * q.Strength) * Math.Exp(-0.5 * z * z));
                    }
                    score += top;
                }
                if (score > best) { best = score; at = t0; }
            }
        return (best, at);
    }

    Fix? Refine(IReadOnlyList<(Sensor S, Onset[] Onsets, double? LevelDb)> heard, Pt p, double t0, double c)
    {
        var used = 0;
        double[,]? inv = null;
        double chi = 0;
        for (var it = 0; it < 12; it++)
        {
            var a = new double[3, 3];
            var b = new double[3];
            used = 0; chi = 0;
            foreach (var (s, on, _) in heard)
            {
                var d = Acoustics.Distance(terrain, p, s.At);
                var r = on.Select(o => o.At - t0 - d / c).MinBy(Math.Abs);
                var sg = Sigma(d, c);
                if (Math.Abs(r) > 5 * sg + 0.02) continue;
                used++;
                chi += r * r / (sg * sg);
                Span<double> j = [
                    (Acoustics.Distance(terrain, new(p.X + 5, p.Y), s.At) - Acoustics.Distance(terrain, new(p.X - 5, p.Y), s.At)) / 10 / c,
                    (Acoustics.Distance(terrain, new(p.X, p.Y + 5), s.At) - Acoustics.Distance(terrain, new(p.X, p.Y - 5), s.At)) / 10 / c,
                    1];
                for (var m = 0; m < 3; m++)
                {
                    b[m] += j[m] * r / (sg * sg);
                    for (var k = 0; k < 3; k++) a[m, k] += j[m] * j[k] / (sg * sg);
                }
            }
            if (used < 3) return null;
            inv = Invert(a);
            if (inv is null) return null;
            double dx = 0, dy = 0, dt = 0;
            for (var k = 0; k < 3; k++) { dx += inv[0, k] * b[k]; dy += inv[1, k] * b[k]; dt += inv[2, k] * b[k]; }
            var len = Math.Sqrt(dx * dx + dy * dy);
            var f = len > 100 ? 100 / len : 1;
            p = terrain.Clamp(new(p.X + dx * f, p.Y + dy * f));
            t0 += dt * f;
            if (len < 0.5) break;
        }
        // if the sensors agree worse than expected, the circle is larger
        var scale = used > 3 ? Math.Max(1, chi / (used - 3)) : 1;
        return new(p, Radius(inv!, scale), used);
    }

    static double Radius(double[,] inv, double scale)
    {
        double sx = inv[0, 0], sy = inv[1, 1], sxy = inv[0, 1];
        var big = (sx + sy) / 2 + Math.Sqrt((sx - sy) * (sx - sy) / 4 + sxy * sxy);
        return Math.Clamp(2.15 * Math.Sqrt(big * scale), 5, 5000);
    }

    /// <summary>Expected error circle for a sound at point p, before anything happens.</summary>
    public double? Expected(Pt p, IEnumerable<Pt> sensors, double tempC)
    {
        var c = Acoustics.SpeedOfSound(tempC);
        var a = new double[3, 3];
        var n = 0;
        foreach (var s in sensors)
        {
            n++;
            var d = Acoustics.Distance(terrain, p, s);
            var w = 1 / Math.Pow(Sigma(d, c), 2);
            Span<double> j = [(p.X - s.X) / Math.Max(1, d) / c, (p.Y - s.Y) / Math.Max(1, d) / c, 1];
            for (var m = 0; m < 3; m++) for (var k = 0; k < 3; k++) a[m, k] += j[m] * j[k] * w;
        }
        return n >= 3 && Invert(a) is { } inv ? Radius(inv, 1) : null;
    }

    static double[,]? Invert(double[,] m)
    {
        double a = m[0, 0], b = m[0, 1], c = m[0, 2], d = m[1, 1], e = m[1, 2], f = m[2, 2];
        double A = d * f - e * e, B = c * e - b * f, C = b * e - c * d;
        var det = a * A + b * B + c * C;
        if (!(Math.Abs(det) > 1e-12 * Math.Abs(a * d * f)) || det == 0) return null;
        return new[,] {
            { A / det, B / det, C / det },
            { B / det, (a * f - c * c) / det, (b * c - a * e) / det },
            { C / det, (b * c - a * e) / det, (a * d - b * b) / det } };
    }
}
