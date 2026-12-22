using System.Globalization;
using System.Text;

namespace SoundMonitor.Core.Field;

/// <summary>A made-up trial that follows the plan: the same files as from the field, with a known result.</summary>
public static class Example
{
    const double Slot = 40, Length = 20;

    /// <param name="shiftMs">Deliberately shifted clock of recorder S2, to check that processing notices it.</param>
    public static void Write(string folder, int seed = 1, double silenceS = 120, double shiftMs = 0, int repeats = 3)
    {
        var origin = new GeoOrigin(45, 20);
        var start = new DateTime(2027, 1, 20, 9, 0, 0, DateTimeKind.Utc);
        var terrain = new Terrain(Terrain.Flat(), 500);
        var w = new Weather();
        Pt[] net = [new(-250, -250), new(250, -250), new(250, 250), new(-250, 250), new(20, -30)];
        Pt[] inside = [new(-120, 90), new(150, 40), new(60, -180), new(-170, -130), new(10, 160)];
        Pt[] outside = [new(420, 80), new(-380, 200), new(60, -450), new(-520, -350), new(300, 520)];
        var places = inside.SelectMany(p => Enumerable.Repeat((p, In: true), repeats)).Concat(outside.Select(p => (p, In: false))).ToList();

        var ci = CultureInfo.InvariantCulture;
        string Geo(Pt p) { var (la, lo) = origin.ToGeo(p); return string.Create(ci, $"{la:0.0000000};{lo:0.0000000}"); }
        var rec = new StringBuilder("recorder;lat;lon;array\n");
        var src = new StringBuilder("no;kind;start;duration_s;lat;lon;temperature;graded\n");
        Directory.CreateDirectory(folder);
        for (var i = 0; i < net.Length; i++) rec.Append($"S{i + 1};{Geo(net[i])};yes\n");
        for (var k = 0; k < places.Count; k++)
            src.Append(string.Create(ci, $"{k + 1};chainsaw;{start.AddSeconds(k * Slot + 18):yyyy-MM-dd HH:mm:ss}Z;{Length};{Geo(places[k].p)};{w.MeasuredTempC};{(places[k].In ? "yes" : "no")}\n"));
        if (silenceS > 0) src.Append(string.Create(ci, $"quiet;silence;{start.AddSeconds(places.Count * Slot):yyyy-MM-dd HH:mm:ss}Z;{silenceS};;;;\n"));
        File.WriteAllText(Path.Combine(folder, Trial.RecordersFile), rec.ToString(), new UTF8Encoding(true));
        File.WriteAllText(Path.Combine(folder, Trial.SourcesFile), src.ToString(), new UTF8Encoding(true));

        Parallel.For(0, net.Length, i =>
        {
            var all = Synth.Background(w, seed * 100 + i, places.Count * Slot + silenceS);
            for (var k = 0; k < places.Count; k++)
            {
                // chainsaw only, without noise: the noise is already in the whole recording
                var shot = new Synth.Shot(SoundKind.Chainsaw, places[k].p, w, 0, seed * 1000 + k) { Length = Length };
                var x = Synth.Record(terrain, shot, net[i], i, addNoise: false);
                var at = (int)((k * Slot + 18 + (i == 1 ? shiftMs / 1000 : 0)) * Synth.Rate);
                for (var j = 0; j < x.Length; j++) all[at + j] += x[j];
            }
            var scale = (float)Math.Pow(10, -100 / 20.0);
            for (var j = 0; j < all.Length; j++) all[j] *= scale;
            var dir = Directory.CreateDirectory(Path.Combine(folder, $"S{i + 1}")).FullName;
            WavFile.Write(Path.Combine(dir, $"{start:yyyyMMdd_HHmmss}_SYNC.WAV"), all, Synth.Rate);
        });
    }
}
