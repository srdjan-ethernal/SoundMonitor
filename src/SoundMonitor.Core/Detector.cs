namespace SoundMonitor.Core;

public enum SoundClass { Unknown, Gunshot, Chainsaw, Vehicle, Firecrackers, Thunder }

/// <summary>Sudden start of a sound: time and strength relative to the strongest on the same sensor (0–1).</summary>
public readonly record struct Onset(double At, double Strength);

/// <summary>Everything a sensor sends when it hears something. The audio stays on the sensor.</summary>
public sealed record SensorReport(string SensorId, SoundClass Class, double Confidence, Onset[] Onsets, double LevelDb, double SnrDb);

/// <summary>
/// Runs on the sensor: finds sound above the noise and estimates what it is. These are rules over sound features;
/// once there are real field recordings, Classify will be replaced by a trained model.
/// </summary>
public static class Detector
{
    const int Frame = Synth.Rate / 200; // 5 ms
    const int Block = 50;               // 250 ms, for lasting sounds

    /// <param name="quiet">Earlier clip of quiet surroundings from the same sensor: what ordinary noise is here.</param>
    public static SensorReport? Listen(string id, float[] x, float[] quiet)
    {
        var n = x.Length / Frame;
        var e = new double[n];
        for (var f = 0; f < n; f++)
        {
            double s = 0;
            for (var i = f * Frame; i < (f + 1) * Frame; i++) s += x[i] * x[i];
            e[f] = s / Frame;
        }
        var slow = new double[n / Block];
        for (var b = 0; b < slow.Length; b++) slow[b] = e.AsSpan(b * Block, Block).ToArray().Average();
        var floor = Math.Max(1e-14, quiet.Average(v => (double)v * v));
        var peak = e.Max();
        var snr = 10 * Math.Log10(peak / floor);

        // lasting sound: at least 2 s continuously above the noise
        var above = floor * Math.Pow(10, Acoustics.DetectLongDb / 10);
        var loudest = Quantile(slow, 0.95);
        var longLimit = Math.Max(above, loudest / 100);
        var longRun = Run(slow, longLimit, out var start);
        var onsets = Onsets(x, e, floor, peak);

        if (longRun >= 8)
        {
            var mean = slow.Skip(start).Take(longRun).Average() - floor;
            var low = LowShare(x, quiet, start * Block * Frame);
            var s = 10 * Math.Log10(1 + mean / floor);
            var cls = low > 0.88 ? SoundClass.Thunder : low > 0.5 ? SoundClass.Vehicle : SoundClass.Chainsaw;
            // a series of bangs with pauses is not an engine
            if (onsets.Count < 4 || cls == SoundClass.Thunder) return new(id, cls, Sure(s + 5), [.. onsets], 10 * Math.Log10(mean), s);
        }
        if (onsets.Count == 0 || snr < Acoustics.DetectDb) return null;
        var kind = onsets.Count >= 4 ? SoundClass.Firecrackers : SoundClass.Gunshot;
        return new(id, kind, onsets.Count == 4 ? 0.4 : Sure(snr), [.. onsets], 10 * Math.Log10(peak), snr);
    }

    static double Sure(double snr) => Math.Clamp(0.5 + (snr - 8) / 50, 0.5, 0.95);

    static int Run(double[] v, double limit, out int start)
    {
        int best = 0, cur = 0; start = 0;
        for (var i = 0; i < v.Length; i++)
        {
            cur = v[i] > limit ? cur + 1 : 0;
            if (cur > best) { best = cur; start = i - cur + 1; }
        }
        return best;
    }

    /// <summary>Starts of sudden sounds, accurate to one sample.</summary>
    static List<Onset> Onsets(float[] x, double[] e, double floor, double peak)
    {
        var res = new List<(double At, double Max)>();
        var limit = Math.Max(floor * 8, peak / 60);
        var quietUntil = -1;
        for (var f = 0; f < e.Length && res.Count < 10; f++)
        {
            if (f < quietUntil || e[f] < limit) continue;
            // sudden jump: much stronger than just before
            double before = 0;
            for (var k = 1; k <= 6; k++) before = Math.Max(before, f - k - 1 >= 0 ? e[f - k - 1] : floor);
            if (e[f] < before * 4) continue;
            var a = Math.Max(0, (f - 1) * Frame);
            var b = Math.Min(x.Length, (f + 2) * Frame);
            double max = 0;
            for (var i = a; i < b; i++) max = Math.Max(max, Math.Abs(x[i]));
            for (var i = a; i < b; i++)
                if (Math.Abs(x[i]) >= Math.Max(0.45 * max, 2.5 * Math.Sqrt(floor))) { res.Add((i / (double)Synth.Rate, max)); break; }
            quietUntil = f + 16;
        }
        var top = res.Count == 0 ? 1 : res.Max(r => r.Max);
        return [.. res.Select(r => new Onset(r.At, r.Max / top))];
    }

    /// <summary>Share of energy in low tones (below ~250 Hz), without the ordinary background noise.</summary>
    static double LowShare(float[] x, float[] quiet, int from)
    {
        var (low, all) = Low(x, from, Math.Min(x.Length, from + 4 * Synth.Rate));
        var (low0, all0) = Low(quiet, 0, quiet.Length);
        return Math.Clamp((low - low0) / Math.Max(all - all0, 1e-9), 0, 1);

        static (double, double) Low(float[] x, int from, int to)
        {
            double a = 0, b = 0, low = 0, all = 0;
            var k = 1 - Math.Exp(-2 * Math.PI * 250 / Synth.Rate);
            for (var i = from; i < to; i++) { a += k * (x[i] - a); b += k * (a - b); low += b * b; all += x[i] * x[i]; }
            return (low / (to - from), all / (to - from));
        }
    }

    static double Quantile(double[] v, double q)
    {
        var s = (double[])v.Clone();
        Array.Sort(s);
        return s[(int)(q * (s.Length - 1))];
    }
}
