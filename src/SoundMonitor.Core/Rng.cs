namespace SoundMonitor.Core;

/// <summary>Fast repeatable random number generator (SplitMix64) with a normal distribution.</summary>
sealed class Rng(int seed)
{
    ulong _s = (ulong)(uint)seed * 0x9E3779B97F4A7C15UL ^ 0xD1B54A32D192ED03UL;
    double _spare = double.NaN;

    ulong Bits()
    {
        var z = _s += 0x9E3779B97F4A7C15UL;
        z = (z ^ z >> 30) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ z >> 27) * 0x94D049BB133111EBUL;
        return z ^ z >> 31;
    }

    /// <summary>Seed from several numbers. HashCode.Combine cannot be used, because it differs on every program start.</summary>
    public static int Mix(params ReadOnlySpan<int> parts)
    {
        var s = 0;
        foreach (var p in parts) s = (int)new Rng(s ^ p).Bits();
        return s;
    }

    public double NextDouble() => (Bits() >> 11) * (1.0 / (1UL << 53));
    public int Next(int n) => (int)(NextDouble() * n);

    public double Gauss()
    {
        if (!double.IsNaN(_spare)) { var v = _spare; _spare = double.NaN; return v; }
        double a, b, q;
        do { a = 2 * NextDouble() - 1; b = 2 * NextDouble() - 1; q = a * a + b * b; } while (q is >= 1 or 0);
        var f = Math.Sqrt(-2 * Math.Log(q) / q);
        _spare = b * f;
        return a * f;
    }
}
