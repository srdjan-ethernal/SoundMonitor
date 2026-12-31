using SoundMonitor.Core.Field;
using SoundMonitor.Core.Recognition;

namespace SoundMonitor.Tests;

public sealed class RecognitionTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("sm-speech-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Close_windows_become_one_part_with_room_on_both_sides()
    {
        var p = Speech.Join("a.wav", default, 60, [(10, .3f), (10.48, .9f), (30, .2f), (59.5, .4f), (0, .2f)]);
        Assert.Equal([(0, 1.96), (9, 12.44), (29, 31.96), (58.5, 60)], p.Select(x => (x.FromS, Math.Round(x.ToS, 2))));
        Assert.Equal(.9f, p[1].Score);
    }

    [Fact]
    public void Deleted_speech_is_gone_from_the_file_and_is_not_processed()
    {
        Example.Write(_dir, silenceS: 0, repeats: 1);
        var before = Trial.Load(_dir);
        var s = before.Sources[2];
        var f = before.Recorders[1].Files[0];
        var from = (s.StartUtc - f.StartUtc).TotalSeconds + 5;
        var old = f.ReadAll(from - 1, 5, f.Rate);

        Speech.Delete(_dir, [new(Path.GetRelativePath(_dir, f.Path), f.StartUtc, from, from + 3, 1)]);

        var t = Trial.Load(_dir);
        var g = t.Recorders[1].Files[0];
        var now = g.ReadAll(from - 1, 5, g.Rate);
        Assert.Equal(f.Samples, g.Samples);
        Assert.All(now[(g.Rate + 1)..(4 * g.Rate - 1)], v => Assert.Equal(0, v));
        Assert.Equal(old[..(g.Rate - 1)], now[..(g.Rate - 1)]);
        Assert.Equal(old[(4 * g.Rate + 1)..], now[(4 * g.Rate + 1)..]);
        Assert.Null(t.Recorders[1].Read(s.StartUtc.AddSeconds(2), 14));
        Assert.NotNull(t.Recorders[0].Read(s.StartUtc.AddSeconds(2), 14));
        Assert.Contains(t.Warnings, w => w.Contains("speech"));
        var r = Analysis.Run(t).Runs;
        Assert.Equal((5, 4), (r[1].Recorders, r[2].Recorders));
    }

    [Fact]
    public void Speech_inside_a_logged_sound_is_kept_apart()
    {
        var at = new DateTime(2027, 1, 20, 9, 0, 0, DateTimeKind.Utc);
        Source[] log = [new("1", SourceKind.Chainsaw, at.AddSeconds(60), 20, null, 10, true), new("q", SourceKind.Silence, at, 500, null, 10, false)];
        Assert.Equal("1", Speech.During(new("a", at, 75, 82, 1), log)?.No);
        Assert.Null(Speech.During(new("a", at, 40, 59, 1), log));
        Assert.Null(Speech.During(new("a", at, 90, 95, 1), log));
    }

    [Fact]
    public void A_file_outside_the_folder_is_not_touched() =>
        Assert.Throws<FieldException>(() => Speech.Delete(_dir, [new("../other.wav", default, 0, 1, 1)]));

    [ModelFact]
    public void Model_knows_silence_from_a_beep()
    {
        using var ears = new Recognizer(ModelFact.Folder);
        Assert.Equal("Silence", ears.Listen(new float[32000]).Top);
        var beep = ears.Listen([.. Enumerable.Range(0, 32000).Select(i => 0.3f * (float)Math.Sin(2 * Math.PI * 1000 * i / 16000))]);
        Assert.Equal("Beep, bleep", beep.Top);
        Assert.True(beep.Speech < Speech.Limit);
    }

    /// <summary>The model is not in the repository, so its test is skipped where it is not downloaded.</summary>
    sealed class ModelFact : FactAttribute
    {
        public static readonly string Folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/SoundMonitor.Web/storage/models/yamnet"));
        public ModelFact() { if (!Recognizer.Installed(Folder)) Skip = "The sound model is not downloaded."; }
    }
}
