using System.Text.Json;
using System.Text.Json.Serialization;

namespace SoundMonitor.Web;

/// <summary>Alarms and answers of each site on disk. The advice learns from them, and they are also labelled examples for a later model.</summary>
public sealed class HistoryStore(IWebHostEnvironment env)
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(env.ContentRootPath, "storage", "history")).FullName;
    static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() }, IgnoreReadOnlyProperties = true };

    string File(string site) => Path.Combine(_dir, site + ".json");

    public List<Alarm> Load(string site)
    {
        if (!System.IO.File.Exists(File(site))) return [];
        try { return JsonSerializer.Deserialize<List<Alarm>>(System.IO.File.ReadAllText(File(site)), Json) ?? []; }
        catch (JsonException)
        {
            // never overwrite a damaged file: somebody may still save what is in it
            System.IO.File.Move(File(site), File(site) + $".damaged-{DateTime.Now:yyyyMMddHHmmss}");
            return [];
        }
    }

    public void Save(string site, List<Alarm> alarms)
    {
        System.IO.File.WriteAllText(File(site) + ".tmp", JsonSerializer.Serialize(alarms, Json));
        System.IO.File.Move(File(site) + ".tmp", File(site), true);
    }

    public void Delete(string site) => System.IO.File.Delete(File(site));
}
