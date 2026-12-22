using SoundMonitor.Core;
using Xunit.Abstractions;

namespace SoundMonitor.Tests;

public class CoreTests(ITestOutputHelper log)
{
    static readonly Pipeline P = new(new Terrain(Terrain.Hills()));
    static readonly Planner Plan = new(P);
    static readonly Weather W = new();
    static readonly List<Sensor> Ten = Plan.Place(10, SoundKind.Rifle, W);

    [Fact]
    public void Exact_times_give_exact_place()
    {
        var loc = P.Locator;
        var c = Acoustics.SpeedOfSound(8);
        var src = new Pt(320, -410);
        var heard = Ten.Take(6).Select(s => (s, new[] { new Onset(3 + Acoustics.Distance(P.Terrain, src, s.At) / c, 1) }, (double?)(90.0 - s.At.To(src) / 50))).ToList();
        Assert.True(loc.ByTime(heard, 8)!.At.To(src) < 2);
    }

    [Fact]
    public void False_onsets_do_not_move_the_fix()
    {
        var c = Acoustics.SpeedOfSound(8);
        var src = new Pt(-500, 700);
        var heard = Ten.Select((s, i) =>
        {
            var t = 3 + Acoustics.Distance(P.Terrain, src, s.At) / c;
            return (s, i % 2 == 0 ? new[] { new Onset(t - 0.31 - 0.05 * i, 0.9), new Onset(t, 1), new Onset(t + 0.4 + 0.07 * i, 0.4) } : [new Onset(t, 1)], (double?)(90.0 - s.At.To(src) / 50));
        }).ToList();
        Assert.True(P.Locator.ByTime(heard, 8)!.At.To(src) < 5);
    }

    [Fact]
    public void Two_sensors_give_no_place() =>
        Assert.Null(P.Locator.ByTime([(Ten[0], [new(1, 1)], 60), (Ten[1], [new(1.4, 1)], 60)], 8));

    [Fact]
    public void Silence_makes_no_report()
    {
        var far = new Synth.Shot(SoundKind.Suppressed, new(2400, 2400), W, 0, 5);
        var falseOnes = Enumerable.Range(0, 1500).AsParallel()
            .Count(i => Detector.Listen("x", Synth.Record(P.Terrain, far with { Seed = i }, new(-2400, -2400), i), Synth.Quiet(W, -i)) is not null);
        Assert.Equal(0, falseOnes);
    }

    [Theory]
    [InlineData(SoundKind.Rifle, 6)]
    [InlineData(SoundKind.Rifle, 10)]
    [InlineData(SoundKind.Suppressed, 10)]
    [InlineData(SoundKind.Firecrackers, 10)]
    public void A_shown_place_is_rarely_far_off(SoundKind kind, int sensors)
    {
        var r = Plan.Trial(Plan.Place(sensors, SoundKind.Rifle, W), kind, W, 200, seed: 77);
        log.WriteLine($"{kind} {sensors}: {r}");
        Assert.True(r.FarOff <= 0.03 * r.Located, r.ToString());
    }

    [Theory]
    [InlineData(SoundKind.Rifle, 0.9)]
    [InlineData(SoundKind.Suppressed, 0.8)]
    [InlineData(SoundKind.Chainsaw, 0.8)]
    [InlineData(SoundKind.Vehicle, 0.8)]
    [InlineData(SoundKind.Firecrackers, 0.8)]
    [InlineData(SoundKind.Thunder, 0.9)]
    public void Sound_kinds_are_told_apart(SoundKind kind, double min)
    {
        var r = Plan.Trial(Ten, kind, W, 60);
        log.WriteLine($"{kind}: {r}");
        Assert.True(r.RightClass >= min * r.Heard, r.ToString());
    }

    [Fact]
    public void Rifle_accuracy_with_ten_sensors()
    {
        var cov = Plan.Cover(Ten, SoundKind.Rifle, W);
        var r = Plan.Trial(Ten, SoundKind.Rifle, W, 200);
        log.WriteLine($"{r} cover3={cov.Share3:P0} cover4={cov.Share4:P0} expected={cov.MedianM:0}");
        Assert.True(r.Located >= 0.75 * r.Shots, r.ToString());
        Assert.True(r.MedianM < 50, r.ToString());
        Assert.True(r.InCircle >= 0.8 * r.Located, r.ToString());
    }

    [Fact]
    public void Engine_place_by_sensor_count()
    {
        foreach (var (kind, n) in new[] { (SoundKind.Chainsaw, 8), (SoundKind.Chainsaw, 12), (SoundKind.Chainsaw, 20), (SoundKind.Vehicle, 30) })
        {
            var r = Plan.Trial(Plan.Place(n, kind, W), kind, W, 100, seed: 3);
            log.WriteLine($"Long {kind} {n}: {r}");
            Assert.True(r.FarOff <= 0.03 * r.Located, r.ToString());
            if (n == 20) Assert.True(r.Located >= 75 && r.MedianM < 30, r.ToString());
        }
    }

    [Fact]
    public void More_sensors_cover_more()
    {
        foreach (var n in new[] { 5, 8, 12, 16 }) log.WriteLine(Plan.Row(n, SoundKind.Rifle, W, 100).ToString());
        Assert.True(Plan.Cover(Plan.Place(16, SoundKind.Rifle, W), SoundKind.Rifle, W).Share4
            > Plan.Cover(Plan.Place(5, SoundKind.Rifle, W), SoundKind.Rifle, W).Share4);
    }

    [Theory]
    [InlineData(Surroundings.Forest, 500, 0.5)]
    [InlineData(Surroundings.Forest, 2500, 0.5)]
    [InlineData(Surroundings.Open, 1500, 0.75)]
    [InlineData(Surroundings.Urban, 1000, 0.5)]
    public void Works_for_other_places_and_sizes(Surroundings around, double zoneHalf, double minLocated)
    {
        var plan = new Planner(new(new Terrain(around == Surroundings.Open ? Terrain.Flat() : Terrain.Hills(21, 250), zoneHalf, around.LossDbPerKm())));
        var w = new Weather(NoiseDb: around.NoiseDb());
        var n = around.SensorsFor(zoneHalf);
        var r = plan.Trial(plan.Place(n, SoundKind.Rifle, w), SoundKind.Rifle, w, 100, seed: 9);
        log.WriteLine($"{around} {2 * zoneHalf / 1000} km, {n} sensors: {r}");
        Assert.True(r.Located >= minLocated * r.Shots, r.ToString());
        Assert.True(r.FarOff <= 0.03 * r.Located, r.ToString());
        Assert.True(r.MedianM < 50, r.ToString());
    }

    [Fact]
    public void Geo_origin_maps_metres_to_degrees()
    {
        var (la, lo) = new GeoOrigin(-33.9, 18.4).ToGeo(new(1000, 1000));
        Assert.Equal(-33.8910, la, 4);
        Assert.Equal(18.4108, lo, 4);
    }
}

public class CorrelatorTests
{
    static readonly Terrain T = new(Terrain.Hills());
    static readonly Weather W = new();

    [Fact]
    public void Noise_alone_gives_no_delays()
    {
        // clips without any common sound
        var bad = Enumerable.Range(0, 40).AsParallel().Sum(k =>
        {
            var clips = Enumerable.Range(0, 6).Select(i => (new Sensor($"S{i}", new(400 * i - 1000, 300 * (i % 3))),
                Synth.Record(T, new(SoundKind.Chainsaw, new(0, 0), W with { NoiseDb = 140 }, 0, k * 10 + i), new(2400, 2400), i))).ToList();
            return Correlator.Delays(clips, "S0", 8).Count(d => d.Key != "S0" && d.Value.Length > 0);
        });
        Assert.InRange(bad, 0, 2);
    }

    [Fact]
    public void Quieter_than_noise_still_gives_the_right_delay()
    {
        var src = new Pt(0, 0);
        var near = new Sensor("A", new(100, 0));
        // the farthest sensor where the chainsaw is at least 5 dB below the noise
        var far = Enumerable.Range(2, 20).Select(i => new Sensor("B", new(-100 * i, 50)))
            .First(s => Acoustics.LevelDb(T, SoundKind.Chainsaw, src, s.At) < W.NoiseDb - 5);
        var shot = new Synth.Shot(SoundKind.Chainsaw, src, W with { WindSpeed = 0 }, 0, 4);
        var d = Correlator.Delays([(near, Synth.Record(T, shot, near.At, 0)), (far, Synth.Record(T, shot, far.At, 1))], "A", 8);
        var exp = (Acoustics.Distance(T, src, far.At) - Acoustics.Distance(T, src, near.At)) / Acoustics.SpeedOfSound(W.TrueTempC);
        Assert.Contains(d["B"], o => Math.Abs(o.At - exp) < 0.08);
    }
}
