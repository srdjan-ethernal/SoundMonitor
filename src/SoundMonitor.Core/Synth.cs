namespace SoundMonitor.Core;

/// <summary>Makes the audio a sensor would hear: signal, echo, noise, clock and position error.</summary>
public static class Synth
{
    public const int Rate = 8000;
    public const double Seconds = 14;
    const double BulletSpeed = 800;

    public sealed record Shot(SoundKind Kind, Pt At, Weather Weather, double BulletDirDeg, int Seed)
    {
        /// <summary>Clip length in seconds.</summary>
        public double Length { get; init; } = Seconds;
    }

    /// <summary>The clip starts when the sound leaves the source. Amplitude 1 corresponds to 0 dB.</summary>
    public static float[] Record(Terrain t, Shot s, Pt mic, int micIndex, bool addNoise = true)
    {
        var rnd = new Rng(Rng.Mix(s.Seed, micIndex, 17));
        var w = s.Weather;
        var buf = new double[(int)(Rate * s.Length)];
        var noise = Math.Pow(10, w.NoiseDb / 20);

        // forest noise: a mix of white and slower noise, with NoiseDb overall level
        if (addNoise) Noise(buf, noise, rnd);

        var (_, extra) = Acoustics.Obstacle(t, s.At, mic);
        var dist = Acoustics.Distance(t, s.At, mic) + extra;
        var flat = Math.Max(1, s.At.To(mic));
        double wa = w.WindToDeg * Math.PI / 180;
        double ux = (mic.X - s.At.X) / flat, uy = (mic.Y - s.At.Y) / flat;
        var speed = Acoustics.SpeedOfSound(w.TrueTempC) + w.WindSpeed * (Math.Sin(wa) * ux + Math.Cos(wa) * uy);
        // clock (GPS) and sensor position error
        var arrive = dist / speed + 0.0005 * rnd.Gauss() + 3 * rnd.Gauss() / speed;
        var level = Acoustics.LevelDb(t, s.Kind, s.At, mic) + 3 * rnd.Gauss();
        var amp = Math.Pow(10, level / 20);

        // timing and kind of the sound are the same for every sensor
        var ev = new Rng(s.Seed);
        switch (s.Kind)
        {
            case SoundKind.Rifle:
            case SoundKind.Suppressed:
                Bang(buf, arrive, amp, 0.004, 0.09, rnd);
                if (Crack(s, mic, dist, Acoustics.SpeedOfSound(w.TrueTempC)) is { } c)
                    Bang(buf, arrive - c, Math.Pow(10, Math.Min(148, 138.0) / 20) / Math.Pow(Math.Max(20, flat), 0.95)
                        * Math.Pow(10, -t.LossDbPerKm * flat / 20000 - Acoustics.Obstacle(t, s.At, mic).LossDb / 20), 0.0008, 0.02, rnd);
                Echo(buf, arrive, amp, 0.09, rnd);
                break;
            case SoundKind.Firecrackers:
                var at = 0.0;
                for (int i = 0, n = 5 + ev.Next(4); i < n; i++)
                {
                    Bang(buf, arrive + at, amp * (0.8 + 0.4 * ev.NextDouble()), 0.002, 0.03, rnd);
                    at += 0.25 + 0.55 * ev.NextDouble();
                }
                break;
            case SoundKind.Thunder:
                Rumble(buf, arrive, amp, rnd);
                break;
            case SoundKind.Chainsaw or SoundKind.Vehicle when level < w.NoiseDb - 40:
                break; // far below the noise, does not change the clip
            default:
                Engine(buf, arrive, amp, dist, EngineSource(s), rnd);
                break;
        }
        return Array.ConvertAll(buf, v => (float)v);
    }

    /// <summary>How long before the shot the crack of a supersonic bullet arrives, if the sensor hears it at all.</summary>
    static double? Crack(Shot s, Pt mic, double dist, double c)
    {
        var a = s.BulletDirDeg * Math.PI / 180;
        double dx = mic.X - s.At.X, dy = mic.Y - s.At.Y;
        var along = dx * Math.Sin(a) + dy * Math.Cos(a);
        var side = Math.Abs(dx * Math.Cos(a) - dy * Math.Sin(a));
        var m = BulletSpeed / c;
        var k = Math.Sqrt(m * m - 1);
        var from = along - side / k; // where the bullet was when the crack left it
        if (from is < 0 or > 700) return null;
        var time = from / BulletSpeed + Math.Sqrt((along - from) * (along - from) + side * side) / c;
        var lead = dist / c - time;
        return lead > 0.02 ? lead : null;
    }

    static void Bang(double[] b, double at, double amp, double pulse, double tail, Rng r)
    {
        var i0 = (int)(at * Rate);
        for (var i = Math.Max(0, i0); i < Math.Min(b.Length, i0 + (int)(6 * tail * Rate)); i++)
        {
            var x = (i / (double)Rate) - at;
            if (x < 0) continue;
            b[i] += amp * ((1 - x / pulse) * Math.Exp(-x / pulse) + 0.35 * r.Gauss() * Math.Exp(-x / tail));
        }
    }

    static void Echo(double[] b, double at, double amp, double tail, Rng r)
    {
        for (var i = 0; i < 2; i++)
            Bang(b, at + 0.25 + 1.3 * r.NextDouble(), amp * Math.Pow(10, -(9 + 8 * r.NextDouble()) / 20), 0.006, tail * 1.5, r);
    }

    static void Rumble(double[] b, double at, double amp, Rng r)
    {
        double a = 0, c = 0;
        for (var i = Math.Max(0, (int)(at * Rate)); i < b.Length; i++)
        {
            var x = i / (double)Rate - at;
            a = 0.97 * a + 0.03 * r.Gauss() * 8;
            c = 0.97 * c + 0.03 * a;
            b[i] += amp * 2.2 * c * (1 - Math.Exp(-x / 0.7)) * Math.Exp(-x / 2.2);
        }
    }

    /// <summary>
    /// The engine is already running when the clip starts, so there is no sharp onset. Sound arrives directly and reflected
    /// from the surroundings, and part of it is distorted on the way so it no longer resembles what other sensors hear.
    /// </summary>
    static void Engine(double[] b, double arrive, double amp, double dist, double[] src, Rng r)
    {
        var same = Math.Exp(-dist / CoherenceM);
        var rest = Math.Sqrt(1 - same * same);
        var paths = new List<(double Delay, double Gain)> { (0, 1) };
        for (var i = 0; i < 4; i++)
            paths.Add((0.004 + 0.09 * r.NextDouble(), (r.Next(2) * 2 - 1) * Math.Pow(10, -(5 + 9 * r.NextDouble()) / 20)));
        var norm = 1 / Math.Sqrt(paths.Sum(p => p.Gain * p.Gain));
        double lp = 0;
        for (var i = 0; i < b.Length; i++)
        {
            double v = 0;
            foreach (var (delay, gain) in paths)
            {
                var at = (i / (double)Rate - arrive - delay + EngineLead) * Rate;
                var k = (int)at;
                if (k < 0 || k + 1 >= src.Length) continue;
                v += gain * (src[k] + (at - k) * (src[k + 1] - src[k]));
            }
            lp = 0.7 * lp + 0.714 * r.Gauss();
            b[i] += amp * (same * norm * v + rest * lp);
        }
    }

    /// <summary>Distance at which the similarity of the sound between sensors drops to a third. An assumption.</summary>
    const double CoherenceM = 1200;
    const double EngineLead = 20;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Shot, Lazy<double[]>> Engines = [];

    /// <summary>Engine sound at the source, the same for every sensor. Average level is 1.</summary>
    static double[] EngineSource(Shot s) => Engines.GetValue(s, k => new(() =>
    {
        var ev = new Rng(k.Seed);
        var saw = k.Kind == SoundKind.Chainsaw;
        var x = new double[(int)((k.Length + EngineLead) * Rate)];
        double idle = saw ? 125 : 38, phase = 0, rpm = idle, target = rpm;
        for (var i = 0; i < x.Length; i++)
        {
            if (ev.Next(Rate) == 0) target = idle * (0.85 + 0.3 * ev.NextDouble());
            rpm += (target - rpm) * 0.0004;
            phase += 2 * Math.PI * rpm / Rate;
            double v = 0;
            for (var h = 1; h <= (saw ? 12 : 5); h++) v += Math.Sin(h * phase + h * h) / Math.Sqrt(saw ? 1 + 0.25 * h : h);
            x[i] = v / (saw ? 1.9 : 1.3) + 0.25 * ev.Gauss();
        }
        var rms = Math.Sqrt(x.Average(v => v * v));
        for (var i = 0; i < x.Length; i++) x[i] /= rms;
        return x;
    })).Value;

    /// <summary>Clip of quiet surroundings that a sensor keeps for comparison.</summary>
    public static float[] Quiet(Weather w, int seed) => Background(w, seed, 4);

    public static float[] Background(Weather w, int seed, double seconds)
    {
        var b = new double[(int)(Rate * seconds)];
        Noise(b, Math.Pow(10, w.NoiseDb / 20), new Rng(seed));
        return Array.ConvertAll(b, v => (float)v);
    }

    static void Noise(double[] buf, double noise, Rng rnd)
    {
        double lp = 0;
        for (var i = 0; i < buf.Length; i++)
        {
            var g = rnd.Gauss();
            lp = 0.9 * lp + g * 0.4359;
            buf[i] = noise * (0.7071 * g + 0.7071 * lp);
        }
    }

}
