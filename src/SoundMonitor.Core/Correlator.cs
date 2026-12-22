using System.Numerics;

namespace SoundMonitor.Core;

/// <summary>
/// For sound without a sharp onset (chainsaw, vehicle): compares clips and finds how much later the same sound reaches each sensor.
/// Because the whole clip is compared, it also uses sensors where the sound is quieter than the noise.
/// </summary>
public static class Correlator
{
    const int Rate = Synth.Rate / 2;      // 4 kHz is enough for an engine and halves the clip size
    const double LowHz = 60, HighHz = 1600;
    /// <summary>How many times stronger than a chance match the peak must be.</summary>
    const double Sure = 6.5;

    /// <summary>Delays relative to the loudest sensor. A sensor without a certain match has none.</summary>
    public static Dictionary<string, Onset[]> Delays(IReadOnlyList<(Sensor S, float[] Clip)> clips, string reference, double tempC)
    {
        var spec = new (double[] Re, double[] Im)[clips.Count];
        Parallel.For(0, clips.Count, i => spec[i] = Spectrum(clips[i].Clip));
        var r = clips.ToList().FindIndex(c => c.S.Id == reference);
        var speed = Acoustics.SpeedOfSound(tempC);
        var res = new Onset[clips.Count][];
        Parallel.For(0, clips.Count, i =>
            res[i] = i == r ? [new(0, 1)] : Peaks(spec[i], spec[r], clips[i].S.At.To(clips[r].S.At) / speed * 1.08 + 0.12));
        return Enumerable.Range(0, clips.Count).ToDictionary(i => clips[i].S.Id, i => res[i]);
    }

    static (double[] Re, double[] Im) Spectrum(float[] x)
    {
        var n = x.Length / 2;
        var size = (int)BitOperations.RoundUpToPowerOf2((uint)(2 * n));
        double[] re = new double[size], im = new double[size];
        for (var i = 0; i < n; i++) re[i] = (x[2 * i] + x[2 * i + 1]) * 0.5;
        Fft(re, im);
        // useful tones only, and levelled, so that one strong engine tone does not drown the others
        for (var k = 0; k < size; k++)
        {
            var hz = (double)k * Rate / size;
            var m = Math.Sqrt(re[k] * re[k] + im[k] * im[k]);
            var f = hz is < LowHz or > HighHz || m == 0 ? 0 : Math.Pow(m, -0.8);
            re[k] *= f; im[k] *= f;
        }
        return (re, im);
    }

    static Onset[] Peaks((double[] Re, double[] Im) x, (double[] Re, double[] Im) reference, double maxLag)
    {
        // x · conj(ref); a conjugated input gives the inverse transform, and the phase sign does not affect the magnitude
        double[] re = new double[x.Re.Length], im = new double[x.Re.Length];
        for (var k = 0; k < re.Length; k++)
        {
            re[k] = x.Re[k] * reference.Re[k] + x.Im[k] * reference.Im[k];
            im[k] = -(x.Im[k] * reference.Re[k] - x.Re[k] * reference.Im[k]);
        }
        Fft(re, im);
        int n = re.Length, lag = Math.Min(n / 2 - 1, (int)(maxLag * Rate)), wide = Math.Min(n / 2 - 1, 6 * Rate);
        double At(int l) { var i = l < 0 ? l + n : l; return Math.Sqrt(re[i] * re[i] + im[i] * im[i]); }

        var all = new double[2 * wide + 1];
        for (var l = -wide; l <= wide; l++) all[l + wide] = At(l);
        Array.Sort(all);
        var noise = all[wide] / 1.177;

        var res = new List<(int Lag, double V)>();
        while (res.Count < 4)
        {
            (int Lag, double V) best = (0, 0);
            for (var l = -lag; l <= lag; l++)
                if (At(l) > best.V && res.All(p => Math.Abs(p.Lag - l) > 0.02 * Rate)) best = (l, At(l));
            if (best.V < Sure * noise || res.Count > 0 && best.V < 0.5 * res[0].V) break;
            res.Add(best);
        }
        return [.. res.Select(p => new Onset((double)p.Lag / Rate, p.V / res[0].V))];
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<int, (double[] C, double[] S)> Twiddles = new();

    static void Fft(double[] re, double[] im)
    {
        var n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            var half = len / 2;
            var (wc, ws) = Twiddles.GetOrAdd(len, l => (
                [.. Enumerable.Range(0, l / 2).Select(k => Math.Cos(-2 * Math.PI * k / l))],
                [.. Enumerable.Range(0, l / 2).Select(k => Math.Sin(-2 * Math.PI * k / l))]));
            for (var i = 0; i < n; i += len)
            {
                var ar = re.AsSpan(i, half); var ai = im.AsSpan(i, half);
                var br = re.AsSpan(i + half, half); var bi = im.AsSpan(i + half, half);
                var k = 0;
                for (; k <= half - Vector<double>.Count; k += Vector<double>.Count)
                {
                    var c = new Vector<double>(wc, k); var s = new Vector<double>(ws, k);
                    var xr = new Vector<double>(br[k..]); var xi = new Vector<double>(bi[k..]);
                    var vr = xr * c - xi * s; var vi = xr * s + xi * c;
                    var yr = new Vector<double>(ar[k..]); var yi = new Vector<double>(ai[k..]);
                    (yr - vr).CopyTo(br[k..]); (yi - vi).CopyTo(bi[k..]);
                    (yr + vr).CopyTo(ar[k..]); (yi + vi).CopyTo(ai[k..]);
                }
                for (; k < half; k++)
                {
                    double vr = br[k] * wc[k] - bi[k] * ws[k], vi = br[k] * ws[k] + bi[k] * wc[k];
                    br[k] = ar[k] - vr; bi[k] = ai[k] - vi; ar[k] += vr; ai[k] += vi;
                }
            }
        }
    }
}
