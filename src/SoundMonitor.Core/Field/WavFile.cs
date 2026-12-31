using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SoundMonitor.Core.Field;

/// <summary>An error in the trial data, with a message for the user.</summary>
public sealed class FieldException(string message) : Exception(message);

/// <summary>A WAV recording whose start is known from its name (UTC), e.g. 20270120_093000_SYNC.WAV. Read piece by piece.</summary>
public sealed partial class WavFile
{
    public string Path { get; private init; } = "";
    public DateTime StartUtc { get; private init; }
    public int Rate { get; private init; }
    public long Samples { get; private init; }
    /// <summary>Position written into the file by the recorder itself, if any.</summary>
    public (double Lat, double Lon)? Position { get; private init; }
    /// <summary>Whether the samples are aligned with GPS time.</summary>
    public bool Synced { get; private init; }
    public DateTime EndUtc => StartUtc.AddSeconds((double)Samples / Rate);

    /// <summary>Parts in seconds from which speech was deleted.</summary>
    IReadOnlyList<(double From, double To)> _deleted = [];
    long _data;
    int _channels, _bytes;
    bool _float;

    [GeneratedRegex(@"(?:^|_)(\d{8}_\d{6})(?:_(\d{3}))?(_SYNC)?\.WAV$", RegexOptions.IgnoreCase)]
    private static partial Regex Name();
    [GeneratedRegex(@"Loc Position:\s*(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)")]
    private static partial Regex Place();

    public static WavFile Open(string path) => Open(path, []);

    public static WavFile Open(string path, IReadOnlyList<(double From, double To)> deleted)
    {
        var file = System.IO.Path.GetFileName(path);
        var m = Name().Match(file);
        if (!m.Success || !DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var start))
            throw new FieldException($"{file}: the name does not show when the recording starts. Expected a name like 20270120_093000_SYNC.WAV.");
        if (m.Groups[2].Success) start = start.AddMilliseconds(int.Parse(m.Groups[2].Value));

        using var f = File.OpenRead(path);
        Span<byte> h = stackalloc byte[12];
        if (f.ReadAtLeast(h, 12, false) < 12 || !h[..4].SequenceEqual("RIFF"u8) || !h[8..].SequenceEqual("WAVE"u8))
            throw new FieldException($"{file} is not a WAV recording.");
        int format = 0, channels = 0, rate = 0, bits = 0;
        long data = 0, size = 0;
        (double, double)? pos = null;
        while (f.ReadAtLeast(h[..8], 8, false) == 8)
        {
            long len = BinaryPrimitives.ReadUInt32LittleEndian(h[4..]), at = f.Position;
            if (h[..4].SequenceEqual("fmt "u8))
            {
                var b = new byte[Math.Min(len, 40)];
                f.ReadExactly(b);
                format = BinaryPrimitives.ReadUInt16LittleEndian(b);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(2));
                rate = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(4));
                bits = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(14));
                if (format == 0xFFFE && b.Length >= 26) format = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(24));
            }
            else if (h[..4].SequenceEqual("data"u8)) { data = at; size = Math.Min(len, f.Length - at); }
            else if (h[..4].SequenceEqual("guan"u8) && len < 100_000)
            {
                var b = new byte[Math.Min(len, f.Length - at)];
                f.ReadExactly(b);
                if (Place().Match(Encoding.UTF8.GetString(b)) is { Success: true } g)
                    pos = (double.Parse(g.Groups[1].Value, CultureInfo.InvariantCulture), double.Parse(g.Groups[2].Value, CultureInfo.InvariantCulture));
            }
            f.Position = Math.Min(f.Length, at + len + (len & 1));
        }
        if (data == 0 || channels == 0 || rate < 4000 || !(format == 1 && bits is 16 or 24 or 32 || format == 3 && bits == 32))
            throw new FieldException($"{file}: this kind of WAV recording is not supported (format {format}, {bits} bits, {rate} Hz).");
        return new()
        {
            Path = path, StartUtc = start, Rate = rate, Samples = size / (channels * bits / 8), Position = pos,
            Synced = m.Groups[3].Success, _deleted = deleted, _data = data, _channels = channels, _bytes = bits / 8, _float = format == 3
        };
    }

    /// <summary>Part of the recording from the given moment, at the rate used for processing. Null if the recording does not cover all of it, or if speech was deleted from it.</summary>
    public float[]? Read(DateTime fromUtc, double seconds, int rate = Synth.Rate)
    {
        var first = (fromUtc - StartUtc).TotalSeconds * Rate;
        var at0 = first / Rate;
        if (_deleted.Any(d => d.From < at0 + seconds && d.To > at0)) return null;
        return Take(first, seconds, rate);
    }

    /// <summary>The same by seconds from the start, whether or not something was deleted.</summary>
    public float[] ReadAll(double fromS, double seconds, int rate) =>
        Take(fromS * Rate, seconds, rate) ?? throw new ArgumentOutOfRangeException(nameof(seconds));

    /// <summary>Overwrites parts of the file with silence, on all channels.</summary>
    public void Silence(IReadOnlyList<(double FromS, double ToS)> parts)
    {
        var frame = _channels * _bytes;
        using var f = new FileStream(Path, FileMode.Open, FileAccess.Write, FileShare.None);
        var zero = new byte[frame * 4096];
        foreach (var (a, b) in parts)
        {
            long i = Math.Clamp((long)Math.Floor(a * Rate), 0, Samples), end = Math.Clamp((long)Math.Ceiling(b * Rate), i, Samples);
            f.Position = _data + i * frame;
            for (; i < end; i += 4096) f.Write(zero, 0, (int)Math.Min(4096, end - i) * frame);
        }
        f.Flush(true);
    }

    float[]? Take(double first, double seconds, int rate)
    {
        var n = (int)Math.Round(seconds * rate);
        if (first < -1e-6 || first + (double)n * Rate / rate > Samples + 1e-6) return null;

        // rate ratio as a fraction: positions repeat, so the filter is computed once per position
        var g = (int)System.Numerics.BigInteger.GreatestCommonDivisor(Rate, rate);
        int up = rate / g, down = Rate / g;
        var cut = Math.Min(1.0, (double)rate / Rate) * 0.94;
        var half = Rate == rate && Math.Abs(first - Math.Round(first)) < 1e-6 ? 0 : (int)Math.Ceiling(16 / cut);
        var from = (long)Math.Floor(first + 1e-9) - half;
        var src = Raw(from, (int)((long)n * down / up) + 2 * half + 3);
        var frac = Math.Max(0, first - Math.Floor(first + 1e-9));
        var res = new float[n];
        if (half == 0) { Array.Copy(src, res, n); return res; }

        var kernels = new double[up][];
        for (var p = 0; p < up; p++)
        {
            // output sample p falls at frac + p·down/up between input samples
            var x = frac + (double)((long)p * down % up) / up;
            var k = new double[2 * half + 2];
            double sum = 0;
            for (var i = 0; i < k.Length; i++)
            {
                var d = i - half - x;
                var w = Math.Abs(d) > half + 1 ? 0 : 0.5 + 0.5 * Math.Cos(Math.PI * d / (half + 1));
                sum += k[i] = (d == 0 ? cut : Math.Sin(Math.PI * cut * d) / (Math.PI * d)) * w;
            }
            for (var i = 0; i < k.Length; i++) k[i] /= sum;
            kernels[p] = k;
        }
        for (var j = 0; j < n; j++)
        {
            var at = (int)((long)j * down / up);
            var k = kernels[j % up];
            double v = 0;
            for (var i = 0; i < k.Length && at + i < src.Length; i++) v += k[i] * src[at + i];
            res[j] = (float)v;
        }
        return res;
    }

    /// <summary>First channel, values −1 to 1. Zeros outside the recording.</summary>
    float[] Raw(long from, int count)
    {
        var res = new float[count];
        long a = Math.Max(0, from), b = Math.Min(Samples, from + count);
        if (b <= a) return res;
        var frame = _channels * _bytes;
        var buf = new byte[(b - a) * frame];
        using (var f = File.OpenRead(Path)) { f.Position = _data + a * frame; f.ReadExactly(buf); }
        for (var i = 0; i < b - a; i++)
        {
            var s = buf.AsSpan(i * frame, _bytes);
            res[a - from + i] = _bytes switch
            {
                2 => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
                3 => (s[0] << 8 | s[1] << 16 | s[2] << 24) / 2147483648f,
                _ => _float ? BinaryPrimitives.ReadSingleLittleEndian(s) : BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648f
            };
        }
        return res;
    }

    /// <summary>Writes a 16-bit mono WAV.</summary>
    public static void Write(string path, float[] x, int rate) { using var f = File.Create(path); Write(f, x, rate); }

    public static void Write(Stream to, float[] x, int rate)
    {
        using var w = new BinaryWriter(to, Encoding.UTF8, leaveOpen: true);
        w.Write("RIFF"u8); w.Write(36 + x.Length * 2); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(x.Length * 2);
        foreach (var v in x) w.Write((short)Math.Clamp(Math.Round(v * 32768f), -32768, 32767));
    }
}
