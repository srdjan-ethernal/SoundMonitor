using System.Globalization;
using System.Text;
using SoundMonitor.Core.Field;
using SoundMonitor.Core.Recognition;

namespace SoundMonitor.Web;

/// <summary>Field trials, each in its own folder. The user copies recordings straight into the folder, because they are too large to send through the browser.</summary>
public sealed class TrialStore(IWebHostEnvironment env)
{
    public const string ResultFile = "result.csv", SurveyFile = "heard.csv", ExampleName = "Example trial";
    public string Root { get; } = Directory.CreateDirectory(Path.Combine(env.ContentRootPath, "storage", "trials")).FullName;

    public List<string> Names() => [.. Directory.GetDirectories(Root).Select(d => Path.GetFileName(d)!).Order()];
    public string Folder(string name) => Path.Combine(Root, name);

    /// <summary>Returns a message if the name cannot be used.</summary>
    public string? Create(string name)
    {
        if (name == "" || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.')) return "The trial name is empty or has a character that is not allowed in a folder name.";
        if (Directory.Exists(Folder(name))) return "A trial with that name already exists.";
        Trial.CreateEmpty(Folder(name));
        return null;
    }

    public void SaveSurvey(Trial t, SurveyResult v, IReadOnlyList<EarAnswer> answers)
    {
        var s = new StringBuilder("from_utc;to_utc;sound;with_the_model;model_hears;lat;lon;circle_90_m;recorders;loudest_at;log_no;really_was\n");
        foreach (var x in v.Finds)
        {
            var g = x.Fix is { } f ? t.Origin.ToGeo(f.At) : ((double, double)?)null;
            s.Append(string.Create(CultureInfo.InvariantCulture, $"{x.FromUtc:yyyy-MM-dd HH:mm:ss};{x.ToUtc:yyyy-MM-dd HH:mm:ss};{x.Class.Name()};{x.Trust.Name()};{(x.Model is { } m ? Words.Hears(m) : "")};{g?.Item1:0.000000};{g?.Item2:0.000000};{x.Fix?.RadiusM:0};{x.Recorders};{x.Loudest};{x.Logged?.No};{Answers.For(x, answers)?.Truth.Name()}\n"));
        }
        File.WriteAllText(Path.Combine(t.Folder, SurveyFile), s.ToString(), new UTF8Encoding(true));
    }

    public void SaveResult(Trial t, Report r, IReadOnlyDictionary<Source, Scores>? model = null)
    {
        var ci = CultureInfo.InvariantCulture;
        var s = new StringBuilder("no;kind;start_utc;recorders;recognised_as;lat;lon;circle_90_m;error_m;clock_difference_ms;note;model_hears;together\n");
        foreach (var x in r.Runs)
        {
            var g = x.Fix is { } f ? t.Origin.ToGeo(f.At) : ((double, double)?)null;
            var m = model?.GetValueOrDefault(x.Source);
            s.Append(string.Create(ci, $"{x.Source.No};{x.Source.Kind.Name()};{x.Source.StartUtc:yyyy-MM-dd HH:mm:ss};{x.Recorders};{x.Heard?.Name()};{g?.Item1:0.000000};{g?.Item2:0.000000};{x.Fix?.RadiusM:0};{x.ErrorM:0.0};{x.SpreadMs:0.00};{x.Note};{(m is null ? "" : Words.Hears(m))};{(m is null ? "" : Together.Of(x.Heard, m).Name())}\n"));
        }
        s.Append("\nsource;recorder;distance_m;level_vs_noise_db;measured;matches\n");
        foreach (var p in r.Pairs) s.Append(string.Create(ci, $"{p.Source};{p.Recorder};{p.DistanceM:0};{p.SnrDb:0.0};{(p.Measured ? "yes" : "estimated")};{(p.Match ? "yes" : "no")}\n"));
        File.WriteAllText(Path.Combine(t.Folder, ResultFile), s.ToString(), new UTF8Encoding(true));
    }
}
