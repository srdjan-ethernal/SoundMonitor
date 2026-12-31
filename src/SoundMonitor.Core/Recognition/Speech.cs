using System.Globalization;
using System.Text;
using SoundMonitor.Core.Field;

namespace SoundMonitor.Core.Recognition;

/// <summary>A part of a recording that sounds like a human voice.</summary>
/// <param name="File">The path inside the trial folder.</param>
public sealed record SpeechPart(string File, DateTime StartUtc, double FromS, double ToS, float Score);

/// <summary>Finds speech in every recording of a trial, and deletes it from the files.</summary>
public static class Speech
{
    /// <summary>The list of deleted parts. A clip that touches one of them is treated as not recorded.</summary>
    public const string ListFile = "speech-deleted.csv";
    /// <summary>Low on purpose: speech that is missed is worse than a dog that has to be crossed off the list.</summary>
    public const float Limit = 0.1f;
    const double Chunk = 30, Before = 1, After = 1;

    /// <summary>All WAV files in the folder, also those that processing does not use, because they hold the same voices.</summary>
    public static List<string> Files(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal)];

    public static List<SpeechPart> Find(string folder, Recognizer ears, Action<double>? progress = null, CancellationToken ct = default)
    {
        var files = Files(folder).Select(WavFile.Open).ToList();
        var total = Math.Max(1, files.Sum(f => Seconds(f)));
        double done = 0;
        var res = new List<SpeechPart>();
        foreach (var f in files)
        {
            var hits = new List<(double At, float Score)>();
            for (var t = 0.0; t < Seconds(f); t += Chunk)
            {
                ct.ThrowIfCancellationRequested();
                // one second more, so that a word on the edge is heard whole
                var len = Math.Min(Chunk + 1, Math.Floor((Seconds(f) - t) * 1000) / 1000);
                if (len < 0.1) break;
                var x = f.ReadAll(t, len, Recognizer.Rate);
                var s = ears.Speech(x);
                for (var i = 0; i < s.Length; i++) if (s[i] >= Limit) hits.Add((t + i * Recognizer.Hop, s[i]));
                progress?.Invoke((done + t) / total);
            }
            done += Seconds(f);
            res.AddRange(Join(Path.GetRelativePath(folder, f.Path), f.StartUtc, Seconds(f), hits));
        }
        return res;
    }

    /// <summary>Windows close to each other become one part, with a second added on both sides.</summary>
    public static List<SpeechPart> Join(string file, DateTime start, double seconds, IReadOnlyList<(double At, float Score)> hits)
    {
        var res = new List<SpeechPart>();
        foreach (var (at, score) in hits.OrderBy(h => h.At))
        {
            double a = Math.Max(0, at - Before), b = Math.Min(seconds, at + Recognizer.Window + After);
            if (res.Count > 0 && a <= res[^1].ToS) res[^1] = res[^1] with { ToS = Math.Max(b, res[^1].ToS), Score = Math.Max(score, res[^1].Score) };
            else res.Add(new(file, start, a, b, score));
        }
        return res;
    }

    /// <summary>Overwrites the parts with silence in the files themselves. This cannot be undone.</summary>
    public static void Delete(string folder, IReadOnlyList<SpeechPart> parts)
    {
        var files = parts.GroupBy(p => p.File).Select(g => (File: Inside(folder, g.Key), Parts: g.Select(p => (p.FromS, p.ToS)).ToList())).ToList();
        // the list first: if writing stops halfway, no half-deleted part is taken for a sound
        var list = Path.Combine(folder, ListFile);
        if (!File.Exists(list)) File.WriteAllText(list, "file;from_s;to_s\n", new UTF8Encoding(true));
        File.AppendAllText(list, string.Concat(parts.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.File};{p.FromS:0.000};{p.ToS:0.000}\n"))));
        foreach (var (file, cut) in files) WavFile.Open(file).Silence(cut);
    }

    /// <summary>Deleted parts by full path of the file.</summary>
    public static ILookup<string, (double From, double To)> Deleted(string folder)
    {
        var list = Path.Combine(folder, ListFile);
        var ci = CultureInfo.InvariantCulture;
        return (File.Exists(list) ? File.ReadLines(list).Skip(1) : [])
            .Select(l => l.Split(';')).Where(c => c.Length == 3)
            .ToLookup(c => Path.GetFullPath(Path.Combine(folder, c[0])), c => (double.Parse(c[1], ci), double.Parse(c[2], ci)), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The logged sound that the part falls into, if any. A chainsaw is easily mistaken for speech, and deleting it would spoil the trial.</summary>
    public static Source? During(SpeechPart p, IEnumerable<Source> sources) => sources.FirstOrDefault(s => s.Kind is not SourceKind.Silence
        && p.StartUtc.AddSeconds(p.FromS) < s.StartUtc.AddSeconds(s.Seconds + 3) && p.StartUtc.AddSeconds(p.ToS) > s.StartUtc);

    static string Inside(string folder, string file)
    {
        var p = Path.GetFullPath(Path.Combine(folder, file));
        return p.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? p : throw new FieldException($"{file} is not in the trial folder.");
    }

    static double Seconds(WavFile f) => (double)f.Samples / f.Rate;
}
