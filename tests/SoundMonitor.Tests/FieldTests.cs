using SoundMonitor.Core.Recognition;
using SoundMonitor.Core;
using SoundMonitor.Core.Field;
using Xunit.Abstractions;

namespace SoundMonitor.Tests;

public sealed class FieldTests(ITestOutputHelper log) : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("sm-field-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Theory]
    [InlineData(8000)] [InlineData(16000)] [InlineData(44100)] [InlineData(48000)]
    public void Any_rate_and_fractional_start_give_the_same_signal(int rate)
    {
        // a 700 Hz tone and a 6 kHz one, which must disappear
        var x = Enumerable.Range(0, rate * 3).Select(i => (float)(0.4 * Math.Sin(2 * Math.PI * 700 * i / rate)
            + (rate > 12000 ? 0.4 * Math.Sin(2 * Math.PI * 6000 * i / rate) : 0))).ToArray();
        var p = Path.Combine(_dir, "20270120_093000_SYNC.WAV");
        WavFile.Write(p, x, rate);
        var f = WavFile.Open(p);
        Assert.Equal(new DateTime(2027, 1, 20, 9, 30, 0, DateTimeKind.Utc), f.StartUtc);
        var from = 1.00013;
        var y = f.Read(f.StartUtc.AddSeconds(from), 1)!;
        Assert.Equal(8000, y.Length);
        var worst = Enumerable.Range(0, y.Length).Max(i => Math.Abs(y[i] - 0.4 * Math.Sin(2 * Math.PI * 700 * (from + i / 8000.0))));
        Assert.True(worst < 0.01, $"{rate}: {worst}");
        Assert.Null(f.Read(f.StartUtc.AddSeconds(2.5), 1));
        Assert.Null(f.Read(f.StartUtc.AddSeconds(-0.5), 1));
    }

    [Fact]
    public void Example_trial_gives_the_known_places()
    {
        Example.Write(_dir);
        var r = Analysis.Run(Trial.Load(_dir));
        foreach (var x in r.Runs) log.WriteLine($"{x.Source.No} {x.Source.Graded} {x.Heard} err={x.ErrorM:0.0} r={x.Fix?.RadiusM:0} {x.Note}");
        foreach (var b in r.Bins) log.WriteLine($"{b}");
        foreach (var c in r.Criteria) log.WriteLine($"{c}");
        log.WriteLine($"loss {r.LossDbPerKm:0.0} overall {r.Overall} false {r.FalseAlarms.Count}/{r.SilenceHours:0.00} h");
        Assert.Equal(Verdict.Go, r.Overall);
        Assert.Equal(15, r.Graded);
        Assert.InRange(r.LossDbPerKm!.Value, 10, 30);
        Assert.Empty(r.FalseAlarms);
    }

    [Fact]
    public void Wrong_true_places_do_not_pass()
    {
        // locations in the log swapped: the calculation must not rely on them
        Example.Write(_dir, silenceS: 0);
        var p = Path.Combine(_dir, Trial.SourcesFile);
        var lines = File.ReadAllLines(p);
        var places = lines.Skip(1).Select(l => string.Join(';', l.Split(';')[4..6])).ToArray();
        File.WriteAllLines(p, lines.Select((l, i) =>
        {
            if (i == 0) return l;
            var c = l.Split(';');
            var q = places[(i + 5) % 15].Split(';');
            (c[4], c[5]) = (q[0], q[1]);
            return string.Join(';', c);
        }));
        var r = Analysis.Run(Trial.Load(_dir));
        log.WriteLine(string.Join(" | ", r.Criteria));
        Assert.Equal(Verdict.Stop, r.Overall);
    }

    [Fact]
    public void A_location_far_off_outside_the_square_counts()
    {
        // the customer gets the money back for any location wrong by more than 300 m
        Example.Write(_dir, silenceS: 0, repeats: 1);
        var p = Path.Combine(_dir, Trial.SourcesFile);
        var lines = File.ReadAllLines(p);
        var c = lines[6].Split(';');
        Assert.Equal("no", c[7]);
        c[4] = "45.0200000";
        lines[6] = string.Join(';', c);
        File.WriteAllLines(p, lines);
        var r = Analysis.Run(Trial.Load(_dir));
        log.WriteLine(string.Join(" | ", r.Criteria));
        Assert.Equal(5, r.Graded);
        Assert.Equal("1", r.Criteria[^1].Value);
        Assert.NotEqual(Verdict.Go, r.Criteria[^1].Verdict);
        Assert.All(r.Criteria.Skip(1).SkipLast(1), x => Assert.Equal(Verdict.Go, x.Verdict));
    }

    [Fact]
    public void Clock_check_measures_the_offset()
    {
        foreach (var (id, ms) in new[] { ("S1", 0.0), ("S2", 0.5), ("S3", 4.0) })
        {
            var x = Synth.Background(new(NoiseDb: 0), id[1], 40).Select(v => v * 0.001f).ToArray();
            var at = (int)Math.Round((20 + ms / 1000) * 8000);
            for (var i = 0; i < 400; i++) x[at + i] += (float)(0.8 * Math.Exp(-i / 60.0) * Math.Cos(i * 0.9));
            WavFile.Write(Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, id)).FullName, "20270120_090000_SYNC.WAV"), x, 8000);
        }
        File.WriteAllText(Path.Combine(_dir, Trial.RecordersFile), "recorder,lat,lon\nS1,45,20\nS2,45,20\nS3,45,20\n");
        File.WriteAllText(Path.Combine(_dir, Trial.SourcesFile), "no,kind,start\n1,clock check,2027-01-20 09:00:20Z\n");
        Assert.Equal(4.0, Analysis.Run(Trial.Load(_dir)).Runs[0].SpreadMs!.Value, 0.3);
    }

    [Theory]
    [InlineData("recorder;lat;lon\nS1;45;20\n", null, "At least 3")]
    [InlineData(null, "no;kind;start\n1;plane;2027-01-20 10:00:00\n", "plane")]
    [InlineData(null, "no;kind;start\n1;chainsaw;yesterday\n", "yesterday")]
    [InlineData(null, "no;start\n1;2027-01-20 10:00:00\n", "kind")]
    [InlineData("recorder;lat;lon\nS1;a;20\n", null, "not a number")]
    public void Mistakes_in_the_tables_are_explained(string? recorders, string? sources, string expected)
    {
        Example.Write(_dir, silenceS: 0, repeats: 1);
        if (recorders is not null) File.WriteAllText(Path.Combine(_dir, Trial.RecordersFile), recorders);
        if (sources is not null) File.WriteAllText(Path.Combine(_dir, Trial.SourcesFile), sources);
        Assert.Contains(expected, Assert.Throws<FieldException>(() => Trial.Load(_dir)).Message);
    }

    [Fact]
    public void Excel_numbers_local_time_and_missing_recordings_work()
    {
        Example.Write(_dir, silenceS: 0, repeats: 1);
        var p = Path.Combine(_dir, Trial.RecordersFile);
        File.WriteAllText(p, File.ReadAllText(p).Replace('.', ',') + "S9;45,0;20,0;yes\n");
        var q = Path.Combine(_dir, Trial.SourcesFile);
        var local = new DateTime(2027, 1, 20, 9, 0, 18, DateTimeKind.Utc).ToLocalTime();
        File.WriteAllText(q, File.ReadAllText(q).Replace("2027-01-20 09:00:18Z", local.ToString("d.M.yyyy. H:mm:ss", System.Globalization.CultureInfo.InvariantCulture)));
        var t = Trial.Load(_dir);
        Assert.Equal(5, t.Recorders.Count);
        Assert.Contains(t.Warnings, w => w.StartsWith("S9"));
        Assert.Equal(new DateTime(2027, 1, 20, 9, 0, 18, DateTimeKind.Utc), t.Sources[0].StartUtc);
    }

    [Fact]
    public void Clap_on_a_meadow_is_located()
    {
        var o = new GeoOrigin(45, 20);
        Pt[] net = [new(-50, -50), new(50, -50), new(50, 50), new(-50, 50), new(4, -6)];
        Pt[] claps = [new(20, 10), new(-30, 25), new(5, -35), new(-20, -20), new(80, 30)];
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        string G(Pt p) { var (a, b) = o.ToGeo(p); return string.Create(ci, $"{a:0.0000000},{b:0.0000000}"); }
        var rec = "recorder,lat,lon\n"; var src = "no,kind,start,lat,lon,temperature\n";
        for (var k = 0; k < claps.Length; k++) src += $"{k},clap,2027-01-20 09:0{k + 1}:00Z,{G(claps[k])},10\n";
        for (var i = 0; i < net.Length; i++)
        {
            rec += $"S{i},{G(net[i])}\n";
            var x = Synth.Background(new(NoiseDb: 0), i, 360).Select(v => v * 0.001f).ToArray();
            for (var k = 0; k < claps.Length; k++)
            {
                var d = claps[k].To(net[i]);
                var at = (int)Math.Round(((k + 1) * 60 + d / Acoustics.SpeedOfSound(10)) * 8000);
                for (var j = 0; j < 300; j++) x[at + j] += (float)(8 / Math.Max(10, d) * Math.Exp(-j / 40.0) * Math.Cos(j * 0.9));
            }
            WavFile.Write(Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "S" + i)).FullName, "20270120_090000_SYNC.WAV"), x, 8000);
        }
        File.WriteAllText(Path.Combine(_dir, Trial.RecordersFile), rec);
        File.WriteAllText(Path.Combine(_dir, Trial.SourcesFile), src);
        var r = Analysis.Run(Trial.Load(_dir));
        foreach (var x in r.Runs) log.WriteLine($"{x.Source.No} {x.Heard} err={x.ErrorM:0.0} {x.Note}");
        Assert.All(r.Runs, x => Assert.True(x.ErrorM < 5, x.Source.No));
        Assert.Equal(Verdict.NotMeasured, r.Overall);
    }

    [Fact]
    public void Sounds_are_found_and_located_without_the_log()
    {
        Example.Write(_dir, repeats: 1);
        var sources = Trial.Load(_dir).Sources;
        File.Delete(Path.Combine(_dir, Trial.SourcesFile));
        Assert.Throws<FieldException>(() => Trial.Load(_dir));

        var v = Survey.Run(Trial.Load(_dir, needLog: false), null, 12);
        foreach (var f in v.Finds) log.WriteLine($"{f.FromUtc:HH:mm:ss}-{f.ToUtc:HH:mm:ss} {f.Class} {f.Fix?.At} r={f.Fix?.RadiusM:0}");
        Assert.Equal(0, v.LoggedAll);
        // every chainsaw inside the square has its own entry, at the right time and place
        Assert.All(sources.Where(s => s.Graded), s => Assert.Contains(v.Finds, f => f.Class == SoundClass.Chainsaw
            && f.FromUtc < s.StartUtc.AddSeconds(s.Seconds) && f.ToUtc > s.StartUtc && f.Fix?.At.To(s.At!.Value) < 30));
        // nothing is found in the two quiet minutes at the end
        Assert.DoesNotContain(v.Finds, f => f.FromUtc > sources.Single(s => s.Kind == SourceKind.Silence).StartUtc);
    }

    static readonly DateTime Night = new(2027, 1, 20, 20, 0, 0, DateTimeKind.Utc);
    static Find Found(int fromS, int toS, SoundClass c, Trust t, string at = "S1") => new(Night.AddSeconds(fromS), Night.AddSeconds(toS), c, t, null, 1, at, Night.AddSeconds(fromS), null, null);

    [Fact]
    public void Answers_show_how_often_each_rating_was_right()
    {
        Find[] list = [Found(0, 30, SoundClass.Chainsaw, Trust.Confirmed), Found(60, 90, SoundClass.Gunshot, Trust.MaybeAnimal),
            Found(120, 150, SoundClass.Gunshot, Trust.NotChecked), Found(180, 210, SoundClass.Gunshot, Trust.NotChecked), Found(240, 270, SoundClass.Gunshot, Trust.NotChecked)];
        var said = new List<EarAnswer>();
        Assert.Equal(list[0], Answers.Next(list, said));
        foreach (var (f, t) in list.Zip([Truth.Chainsaw, Truth.Animal, Truth.Animal, Truth.CannotTell])) Answers.Set(said, f, t);
        Assert.Equal(list[4], Answers.Next(list, said));
        Answers.Set(said, list[4], Truth.Gunshot);
        Assert.Null(Answers.Next(list, said));

        var c = Answers.Check(list, said);
        Assert.Equal((1, 1, 1), (c.Single(x => x.Trust == Trust.MaybeAnimal).Listed, c.Single(x => x.Trust == Trust.MaybeAnimal).Answered, c.Single(x => x.Trust == Trust.MaybeAnimal).Right));
        var shots = c.Single(x => x.Class == SoundClass.Gunshot && x.Trust == Trust.NotChecked);
        Assert.Equal((3, 2, 1), (shots.Listed, shots.Answered, shots.Right));
        Assert.Equal([(Truth.Animal, 1)], shots.Mistakes);
    }

    [Fact]
    public void Answers_survive_saving_and_a_new_pass_with_slightly_moved_times()
    {
        Directory.CreateDirectory(_dir);
        var said = new List<EarAnswer>();
        Answers.Set(said, Found(100, 160, SoundClass.Chainsaw, Trust.Unsure), Truth.Vehicle);
        Answers.Set(said, Found(100, 160, SoundClass.Chainsaw, Trust.Unsure), Truth.Chainsaw); // changed their mind
        Answers.Save(_dir, said);
        var back = Answers.Load(_dir);
        Assert.Equal(said, back);
        Assert.Equal(Truth.Chainsaw, Answers.For(Found(110, 170, SoundClass.Chainsaw, Trust.Confirmed), back)?.Truth);
        Assert.Null(Answers.For(Found(150, 210, SoundClass.Chainsaw, Trust.Unsure), back));
        Assert.Null(Answers.For(Found(100, 160, SoundClass.Chainsaw, Trust.Unsure, "S2"), back));

        File.AppendAllText(Path.Combine(_dir, Answers.FileName), "20.1.2027. 20:04;x;S1;Chainsaw;Unsure;Chainsaw\n");
        Assert.Throws<FieldException>(() => Answers.Load(_dir));
    }

    [Fact]
    public void Report_puts_the_person_before_the_program_and_leaves_nothing_out()
    {
        static Fix At(double x) => new(new(x, 0), 10, 5);
        Find[] list = [Found(0, 30, SoundClass.Chainsaw, Trust.Confirmed) with { Fix = At(0) }, Found(60, 90, SoundClass.Chainsaw, Trust.Confirmed),
            Found(120, 150, SoundClass.Chainsaw, Trust.Unsure) with { Fix = At(60) }, Found(180, 210, SoundClass.Gunshot, Trust.NotChecked), Found(240, 270, SoundClass.Gunshot, Trust.MaybeAnimal),
            Found(300, 330, SoundClass.Chainsaw, Trust.Doubtful), Found(360, 390, SoundClass.Vehicle, Trust.NotChecked), Found(420, 450, SoundClass.Gunshot, Trust.MaybeAnimal),
            Found(480, 510, SoundClass.Chainsaw, Trust.Confirmed) with { Fix = At(500) },
            Found(540, 570, SoundClass.Chainsaw, Trust.Confirmed) with { Fix = At(510) }, Found(900, 930, SoundClass.Chainsaw, Trust.Confirmed) with { Fix = At(50) }];
        var said = new List<EarAnswer>();
        Answers.Set(said, list[1], Truth.Animal);
        Answers.Set(said, list[2], Truth.Chainsaw);
        Answers.Set(said, list[7], Truth.Gunshot);
        var r = NightReport.Make(list, said);
        Assert.Equal([Standing.Reliable, Standing.Other, Standing.Reliable, Standing.ToCheck, Standing.ProbablyNot, Standing.ProbablyNot, Standing.Other, Standing.Reliable, Standing.Reliable, Standing.Reliable, Standing.Reliable],
            r.Entries.Select(e => e.Standing));
        // the two at 500 m are one job with a short break
        Assert.Equal([list[0], list[2], list[10]], Assert.Single(r.Repeated).Times.Select(e => e.Find));
    }

    [Fact]
    public void Word_file_is_valid_with_any_text()
    {
        var p = Path.Combine(_dir, "report.docx");
        new WordFile().Title("A & B <1>\u0001").Table([1, 2], ["a", "b"], [["\"x\"", "°"]]).Save(p);
        using var z = System.IO.Compression.ZipFile.OpenRead(p);
        foreach (var e in z.Entries) { using var s = e.Open(); System.Xml.Linq.XDocument.Load(s); }
        using var d = z.GetEntry("word/document.xml")!.Open();
        Assert.Contains("A & B <1>", System.Xml.Linq.XDocument.Load(d).Root!.Value);
    }
}
