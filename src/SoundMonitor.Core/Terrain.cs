namespace SoundMonitor.Core;

/// <summary>A point in metres from the centre of the area: X east, Y north.</summary>
public readonly record struct Pt(double X, double Y)
{
    public double To(Pt o) => Math.Sqrt((X - o.X) * (X - o.X) + (Y - o.Y) * (Y - o.Y));
}

/// <summary>Relief of the area: a square N×N grid of heights, first row is south. The protected zone is in the middle.</summary>
public sealed class Terrain
{
    public const int N = 101;
    /// <summary>Belt around the zone where sensors and teams may stand.</summary>
    public const double Margin = 1000;

    public double[] Heights { get; }
    public double ZoneHalf { get; }
    public double Half => ZoneHalf + Margin;
    public double Step => 2 * Half / (N - 1);
    /// <summary>Sound loss through the surroundings, dB per kilometre.</summary>
    public double LossDbPerKm { get; }

    public Terrain(double[] heights, double zoneHalf = 1500, double lossDbPerKm = 20)
    {
        if (heights.Length != N * N) throw new ArgumentException($"Expected {N * N} heights, got {heights.Length}.");
        (Heights, ZoneHalf, LossDbPerKm) = (heights, zoneHalf, lossDbPerKm);
    }

    public static double[] Flat() => new double[N * N];

    /// <summary>Made-up hilly terrain, always the same for the same seed.</summary>
    public static double[] Hills(int seed = 7, double relief = 450)
    {
        var r = new Random(seed);
        var waves = Enumerable.Range(0, 28).Select(i =>
        {
            var f = 0.7 + i * 0.28;
            var a = r.NextDouble() * 2 * Math.PI;
            return (Fx: f * Math.Cos(a), Fy: f * Math.Sin(a), Ph: r.NextDouble() * 2 * Math.PI, Amp: Math.Pow(f, -1.5));
        }).ToArray();
        var h = new double[N * N];
        for (var j = 0; j < N; j++)
            for (var i = 0; i < N; i++)
                h[j * N + i] = waves.Sum(w => w.Amp * Math.Sin(2 * Math.PI * (w.Fx * i + w.Fy * j) / N + w.Ph));
        double min = h.Min(), max = h.Max();
        return Array.ConvertAll(h, v => 300 + relief * (v - min) / (max - min));
    }

    public double Height(double x, double y)
    {
        var fx = Math.Clamp((x + Half) / Step, 0, N - 1.000001);
        var fy = Math.Clamp((y + Half) / Step, 0, N - 1.000001);
        int i = (int)fx, j = (int)fy;
        double u = fx - i, v = fy - j;
        double H(int a, int b) => Heights[b * N + a];
        return (H(i, j) * (1 - u) + H(i + 1, j) * u) * (1 - v) + (H(i, j + 1) * (1 - u) + H(i + 1, j + 1) * u) * v;
    }

    public Pt Clamp(Pt p) => new(Math.Clamp(p.X, -Half + 20, Half - 20), Math.Clamp(p.Y, -Half + 20, Half - 20));
}

/// <summary>Converts between metres and geographic coordinates around the centre.</summary>
public readonly record struct GeoOrigin(double Lat, double Lon)
{
    const double Ky = 111_132;
    double Kx => 111_320 * Math.Cos(Lat * Math.PI / 180);
    public (double Lat, double Lon) ToGeo(Pt p) => (Lat + p.Y / Ky, Lon + p.X / Kx);
    public Pt ToPt(double lat, double lon) => new((lon - Lon) * Kx, (lat - Lat) * Ky);
}
