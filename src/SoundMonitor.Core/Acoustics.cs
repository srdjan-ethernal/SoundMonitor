namespace SoundMonitor.Core;

public enum SoundKind { Rifle, Suppressed, Chainsaw, Vehicle, Firecrackers, Thunder }

/// <summary>True conditions in the simulation. The system knows only the measured temperature, not the wind.</summary>
public sealed record Weather(double MeasuredTempC = 8, double TrueTempC = 9.5, double WindSpeed = 3, double WindToDeg = 60, double NoiseDb = 38);

/// <summary>How much sound reaches a sensor from a point. A simplified model; the numbers must be confirmed in the field.</summary>
public static class Acoustics
{
    /// <summary>How far above the noise a sound must be for a sensor to notice it.</summary>
    public const double DetectDb = 10;
    /// <summary>The same for a lasting sound: it can be averaged, so less is enough.</summary>
    public const double DetectLongDb = 3;
    const double MicHeight = 4, SourceHeight = 1.5, Wavelength = 0.7;

    public static double SourceDb(SoundKind k) => k switch
    {
        SoundKind.Rifle => 160,
        SoundKind.Suppressed => 135,
        SoundKind.Chainsaw => 112,
        SoundKind.Vehicle => 100,
        SoundKind.Firecrackers => 145,
        _ => 185
    };

    public static double SpeedOfSound(double tempC) => 331.3 + 0.606 * tempC;

    public static double Distance(Terrain t, Pt src, Pt mic)
    {
        var dz = t.Height(src.X, src.Y) + SourceHeight - t.Height(mic.X, mic.Y) - MicHeight;
        var d = src.To(mic);
        return Math.Sqrt(d * d + dz * dz);
    }

    /// <summary>Loss caused by a hill (dB) and how much longer the path over the hill is (m).</summary>
    public static (double LossDb, double ExtraM) Obstacle(Terrain t, Pt a, Pt b)
    {
        var d = a.To(b);
        if (d < 60) return (0, 0);
        double za = t.Height(a.X, a.Y) + SourceHeight, zb = t.Height(b.X, b.Y) + MicHeight;
        var steps = (int)Math.Ceiling(d / 50);
        double worst = double.NegativeInfinity, at = 0;
        for (var i = 1; i < steps; i++)
        {
            var f = (double)i / steps;
            var over = t.Height(a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f) - (za + (zb - za) * f);
            // the same obstruction matters more near either end
            var v = over / Math.Sqrt(f * (1 - f));
            if (v > worst) { worst = v; at = f; }
        }
        if (steps < 2) return (0, 0);
        double h = worst * Math.Sqrt(at * (1 - at)), d1 = d * at, d2 = d - d1;
        var extra = Math.Sqrt(d1 * d1 + h * h) + Math.Sqrt(d2 * d2 + h * h) - d;
        var n = Math.Sign(h) * 2 * extra / Wavelength;
        var loss = n <= -0.1 ? 0 : Math.Min(25, 10 * Math.Log10(3 + 20 * n));
        return (Math.Max(0, loss), h > 0 ? extra : 0);
    }

    public static double LevelDb(Terrain t, SoundKind k, Pt src, Pt mic)
    {
        var r = Math.Max(1, Distance(t, src, mic));
        return SourceDb(k) - 20 * Math.Log10(r) - t.LossDbPerKm * r / 1000 - Obstacle(t, src, mic).LossDb;
    }

    public static bool Hears(Terrain t, SoundKind k, Pt src, Pt mic, double noiseDb) =>
        LevelDb(t, k, src, mic) >= noiseDb + (k is SoundKind.Chainsaw or SoundKind.Vehicle ? DetectLongDb : DetectDb);

    /// <summary>
    /// Whether a sensor helps to compute the location. For chainsaws and vehicles whole clips are compared, so a sensor
    /// where the sound is quieter than the noise also helps. The limits were measured in simulation.
    /// </summary>
    public static bool Helps(Terrain t, SoundKind k, Pt src, Pt mic, double noiseDb) =>
        LevelDb(t, k, src, mic) >= noiseDb + k switch { SoundKind.Chainsaw => -11, SoundKind.Vehicle => -5, _ => DetectDb };
}
