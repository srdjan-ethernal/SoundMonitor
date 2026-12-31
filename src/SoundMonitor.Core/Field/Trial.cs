using System.Globalization;
using System.Text;

namespace SoundMonitor.Core.Field;

public enum SourceKind { Chainsaw, Vehicle, Gunshot, Firecrackers, Clap, ClockCheck, Silence }

public sealed record Recorder(string Id, Pt At, bool InNetwork, IReadOnlyList<WavFile> Files)
{
    public float[]? Read(DateTime from, double seconds, int rate = Synth.Rate) =>
        Files.Select(f => from >= f.StartUtc && from < f.EndUtc ? f.Read(from, seconds, rate) : null).FirstOrDefault(x => x is not null);
}

public sealed record Source(string No, SourceKind Kind, DateTime StartUtc, double Seconds, Pt? At, double TempC, bool Graded);

/// <summary>
/// One field trial: a folder with recorders.csv, sources.csv and one subfolder of WAV recordings per recorder.
/// </summary>
public sealed class Trial
{
    public const string RecordersFile = "recorders.csv", SourcesFile = "sources.csv", ReliefFile = "relief.txt";
    public required string Folder { get; init; }
    public required GeoOrigin Origin { get; init; }
    public required IReadOnlyList<Recorder> Recorders { get; init; }
    public required IReadOnlyList<Source> Sources { get; init; }
    public required double ZoneHalf { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }
    public bool HasRelief => Relief() is not null;

    public Terrain Terrain() => new(Relief() ?? SoundMonitor.Core.Terrain.Flat(), ZoneHalf);

    // the relief is valid only for the recorder positions it was downloaded for
    string ReliefKey => string.Create(CultureInfo.InvariantCulture, $"{Origin.Lat:0.00000};{Origin.Lon:0.00000};{ZoneHalf:0}");

    double[]? Relief()
    {
        var p = Path.Combine(Folder, ReliefFile);
        if (!File.Exists(p)) return null;
        var l = File.ReadAllLines(p);
        return l.Length == SoundMonitor.Core.Terrain.N * SoundMonitor.Core.Terrain.N + 1 && l[0] == ReliefKey
            ? [.. l.Skip(1).Select(v => double.Parse(v, CultureInfo.InvariantCulture))] : null;
    }

    public void SaveRelief(double[] heights) => File.WriteAllLines(Path.Combine(Folder, ReliefFile),
        heights.Select(h => h.ToString("0.0", CultureInfo.InvariantCulture)).Prepend(ReliefKey));

    public static void CreateEmpty(string folder)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, RecordersFile), "recorder;lat;lon;array\nS1;;;yes\nS2;;;yes\nS3;;;yes\nS4;;;yes\nS5;;;yes\nS6;;;no\n", new UTF8Encoding(true));
        File.WriteAllText(Path.Combine(folder, SourcesFile), "no;kind;start;duration_s;lat;lon;temperature;graded\n", new UTF8Encoding(true));
        for (var i = 1; i <= 6; i++) Directory.CreateDirectory(Path.Combine(folder, "S" + i));
    }

    /// <param name="needLog">False when only the recordings matter. The log is still used if it is filled in.</param>
    public static Trial Load(string folder, bool needLog = true)
    {
        var warn = new List<string>();
        var deleted = Recognition.Speech.Deleted(folder);
        var raw = new List<(string Id, double Lat, double Lon, bool Net, List<WavFile> Files)>();
        foreach (var r in Rows(Path.Combine(folder, RecordersFile), "recorder"))
        {
            var id = r["recorder"];
            if (id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id is "." or "..") throw new FieldException($"The recorder name \"{id}\" is not valid.");
            var net = !r.GetValueOrDefault("array", "yes").StartsWith("n", StringComparison.OrdinalIgnoreCase);
            var dir = Path.Combine(folder, id);
            var files = Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Where(f => f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)).Select(f => WavFile.Open(f, [.. deleted[Path.GetFullPath(f)]])).OrderBy(f => f.StartUtc).ToList()
                : [];
            // use only aligned recordings from the folder, if there are any
            if (files.Any(f => f.Synced)) files = [.. files.Where(f => f.Synced)];
            if (files.Count == 0) { warn.Add($"{id}: no recordings, so it is not used."); continue; }
            if (net && files.Any(f => !f.Synced)) warn.Add($"{id}: the recordings did not go through AudioMoth GPS Sync App (the name does not end with _SYNC), so their time may be off.");

            var lat = Number(r, "lat"); var lon = Number(r, "lon");
            if (lat is null || lon is null)
            {
                if (files.Select(f => f.Position).FirstOrDefault(p => p is not null) is { } p) (lat, lon) = (p.Lat, p.Lon);
                else if (net) throw new FieldException($"{id}: the position is missing in {RecordersFile} and in the recordings.");
                else (lat, lon) = (null, null); // the position of a recorder outside the array is not used in the calculation
            }
            if (lat is not null) Check(id, lat.Value, lon!.Value);
            raw.Add((id, lat ?? 0, lon ?? 0, net, files));
        }
        if (raw.GroupBy(r => r.Id).FirstOrDefault(g => g.Count() > 1) is { } dup) throw new FieldException($"Recorder {dup.Key} is listed twice.");
        var main = raw.Where(r => r.Net).ToList();
        if (main.Count < 3) throw new FieldException($"At least 3 recorders with recordings are needed to compute a location, but there are {main.Count}.");

        var origin = new GeoOrigin(main.Average(r => r.Lat), main.Average(r => r.Lon));
        var rec = raw.Select(r => new Recorder(r.Id, origin.ToPt(r.Lat, r.Lon), r.Net, r.Files)).ToList();
        var reach = rec.Where(r => r.InNetwork).Max(r => Math.Max(Math.Abs(r.At.X), Math.Abs(r.At.Y)));
        if (reach > 6000) throw new FieldException("The recorders are more than 6 km apart. Check the coordinates.");

        var src = new List<Source>();
        foreach (var r in !needLog && !File.Exists(Path.Combine(folder, SourcesFile)) ? [] : Rows(Path.Combine(folder, SourcesFile), "no", "kind", "start"))
        {
            var no = r["no"];
            var kind = Kind(r["kind"]) ?? throw new FieldException($"Source {no}: unknown kind \"{r["kind"]}\".");
            var lat = Number(r, "lat"); var lon = Number(r, "lon");
            Pt? at = null;
            if (lat is not null && lon is not null) { Check("Source " + no, lat.Value, lon.Value); at = origin.ToPt(lat.Value, lon.Value); }
            var sec = Number(r, "duration_s") ?? (kind is SourceKind.Chainsaw or SourceKind.Vehicle ? 60 : 1);
            if (sec is <= 0 or > 100_000) throw new FieldException($"Source {no}: the duration is not valid.");
            src.Add(new(no, kind, Time(no, r["start"]), sec, at, Number(r, "temperature") ?? 10,
                r.GetValueOrDefault("graded", "").StartsWith("y", StringComparison.OrdinalIgnoreCase)));
        }
        if (needLog && src.Count == 0) throw new FieldException($"{SourcesFile} has no sources.");
        if (deleted.Count > 0) warn.Add("Parts with speech were deleted. Processing skips a recorder at those times.");
        if (src.Any(s => s.Kind is SourceKind.Chainsaw && s.At is null)) warn.Add("Some chainsaws have no true location entered, so their error is not computed.");
        return new() { Folder = folder, Origin = origin, Recorders = rec, Sources = src, ZoneHalf = Math.Max(500, reach + 100), Warnings = warn };
    }

    static void Check(string who, double lat, double lon)
    {
        if (lat is < -85 or > 85 || lon is < -180 or > 180) throw new FieldException($"{who}: the coordinates are not valid.");
    }

    static SourceKind? Kind(string s) => s.Trim().ToLowerInvariant() switch
    {
        "chainsaw" => SourceKind.Chainsaw,
        "vehicle" => SourceKind.Vehicle,
        "gunshot" => SourceKind.Gunshot,
        "firecrackers" => SourceKind.Firecrackers,
        "clap" => SourceKind.Clap,
        "clock check" => SourceKind.ClockCheck,
        "silence" => SourceKind.Silence,
        _ => null
    };

    /// <summary>Log times are local, by the clock of the computer that processes them. With "Z" at the end they are UTC.</summary>
    static DateTime Time(string no, string s)
    {
        s = s.Trim();
        var utc = s.EndsWith('Z');
        string[] formats = ["yyyy-MM-dd H:mm:ss", "yyyy-MM-dd'T'HH:mm:ss", "d.M.yyyy H:mm:ss", "d.M.yyyy. H:mm:ss", "yyyy-MM-dd H:mm", "d.M.yyyy H:mm", "d.M.yyyy. H:mm"];
        if (!DateTime.TryParseExact(utc ? s[..^1].TrimEnd() : s, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            throw new FieldException($"Source {no}: the time \"{s}\" is not valid. Enter it like 2027-01-20 10:30:00.");
        return utc ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : TimeZoneInfo.ConvertTimeToUtc(t, TimeZoneInfo.Local);
    }

    static double? Number(Dictionary<string, string> r, string key)
    {
        if (!r.TryGetValue(key, out var s) || s == "") return null;
        return double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v)
            ? v : throw new FieldException($"\"{s}\" in column {key} is not a number.");
    }

    static List<Dictionary<string, string>> Rows(string path, params string[] need)
    {
        if (!File.Exists(path)) throw new FieldException($"The file {Path.GetFileName(path)} is missing.");
        // Excel sometimes keeps the file open
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var rd = new StreamReader(fs);
        var lines = rd.ReadToEnd().Split('\n').Select(l => l.Trim('\r', ' ', '\uFEFF')).Where(l => l.Trim(';', ',', '\t') != "").ToList();
        if (lines.Count == 0) throw new FieldException($"{Path.GetFileName(path)} is empty.");
        var sep = new[] { ';', '\t', ',' }.First(c => lines[0].Contains(c) || c == ',');
        string[] Cells(string l) => [.. l.Split(sep).Select(c => c.Trim().Trim('"'))];
        var head = Cells(lines[0]).Select(h => h.ToLowerInvariant()).ToArray();
        foreach (var n in need) if (!head.Contains(n)) throw new FieldException($"{Path.GetFileName(path)}: the column \"{n}\" is missing.");
        var res = new List<Dictionary<string, string>>();
        foreach (var l in lines.Skip(1))
        {
            var c = Cells(l);
            var d = new Dictionary<string, string>();
            for (var i = 0; i < head.Length; i++) d[head[i]] = i < c.Length ? c[i] : "";
            foreach (var n in need) if (d[n] == "") throw new FieldException($"{Path.GetFileName(path)}: the column \"{n}\" is empty in one row.");
            res.Add(d);
        }
        return res;
    }
}
