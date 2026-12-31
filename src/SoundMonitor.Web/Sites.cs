using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using SoundMonitor.Core;

namespace SoundMonitor.Web;

public enum Purpose { Poaching, Logging, UrbanShots, Guarding }
public enum Priority { Urgent, Check, Info }

public sealed record Team(string Name, Pt At);

/// <summary>One monitored site. Without coordinates it is an example on made-up terrain.</summary>
public sealed record Site(string Id, string Name, GeoOrigin? Origin, double ZoneHalf, Surroundings Around, Purpose Purpose,
    Dictionary<SoundClass, Priority> Rules, Sensor[] Sensors, Team[] Teams, double[] Heights, string[]? Broken = null)
{
    [JsonIgnore] public Weather Weather => new(NoiseDb: Around.NoiseDb());
    /// <summary>Simulation only: sensors without those that were made deaf to try the advice.</summary>
    [JsonIgnore] public Sensor[] Working => Broken is null ? Sensors : [.. Sensors.Where(s => !Broken.Contains(s.Id))];

    /// <summary>What is urgent depends on the purpose. Unknown sounds and firecrackers stay at least "check", because they may be gunshots.</summary>
    public static Dictionary<SoundClass, Priority> RulesFor(Purpose p) => new()
    {
        [SoundClass.Gunshot] = Priority.Urgent,
        [SoundClass.Chainsaw] = p switch { Purpose.Logging or Purpose.Poaching => Priority.Urgent, Purpose.Guarding => Priority.Check, _ => Priority.Info },
        [SoundClass.Vehicle] = p switch { Purpose.UrbanShots => Priority.Info, Purpose.Guarding => Priority.Urgent, _ => Priority.Check },
        [SoundClass.Firecrackers] = Priority.Check,
        [SoundClass.Thunder] = Priority.Info,
        [SoundClass.Unknown] = Priority.Check
    };

    public static Site Create(string name, GeoOrigin? origin, double zoneHalf, Surroundings around, Purpose purpose, double[] heights)
    {
        var t = new Terrain(heights, zoneHalf, around.LossDbPerKm());
        var main = purpose == Purpose.Logging ? SoundKind.Chainsaw : SoundKind.Rifle;
        var sensors = new Planner(new(t)).Place(around.SensorsFor(zoneHalf, main), main, new(NoiseDb: around.NoiseDb()));
        var d = zoneHalf + 300;
        return new(Guid.NewGuid().ToString("N"), name, origin, zoneHalf, around, purpose, RulesFor(purpose), [.. sensors],
            [new("Team 1", new(-d, -d)), new("Team 2", new(d, d))], heights);
    }
}

/// <summary>Sites stored on disk, one file each.</summary>
public sealed class SiteStore(IWebHostEnvironment env)
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(env.ContentRootPath, "storage", "sites")).FullName;
    static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    public List<Site> Load() => [.. Directory.GetFiles(_dir, "*.json").OrderBy(File.GetCreationTimeUtc)
        .Select(f => JsonSerializer.Deserialize<Site>(File.ReadAllText(f), Json)!)];

    public void Save(Site s)
    {
        var path = Path.Combine(_dir, s.Id + ".json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(s, Json));
        File.Move(path + ".tmp", path, true);
    }

    public void Delete(string id) => File.Delete(Path.Combine(_dir, id + ".json"));
}

/// <summary>Downloads heights (SRTM) from the public service opentopodata.org. The service therefore learns the site's coordinates.</summary>
public sealed class ElevationService(HttpClient http)
{
    const int PerCall = 100;

    public async Task<double[]> Fetch(GeoOrigin origin, double zoneHalf, Action<double> progress, CancellationToken ct)
    {
        double half = zoneHalf + Terrain.Margin, step = 2 * half / (Terrain.N - 1);
        var pts = new List<string>();
        for (var j = 0; j < Terrain.N; j++)
            for (var i = 0; i < Terrain.N; i++)
            {
                var (la, lo) = origin.ToGeo(new(-half + i * step, -half + j * step));
                pts.Add(string.Create(CultureInfo.InvariantCulture, $"{la:0.000000},{lo:0.000000}"));
            }
        var res = new List<double>();
        foreach (var chunk in pts.Chunk(PerCall))
        {
            for (var attempt = 1; ; attempt++)
            {
                string problem;
                try
                {
                    using var r = await http.PostAsJsonAsync("https://api.opentopodata.org/v1/srtm30m",
                        new { locations = string.Join('|', chunk), interpolation = "cubic" }, ct);
                    if (r.IsSuccessStatusCode)
                    {
                        var body = await r.Content.ReadFromJsonAsync<Reply>(ct);
                        if (body?.Results?.Length != chunk.Length) throw new HttpRequestException("incomplete response");
                        res.AddRange(body.Results.Select(x => x.Elevation ?? 0)); // the sea has no height
                        break;
                    }
                    problem = $"status {(int)r.StatusCode}";
                }
                // stuck connection: a new one often gets through
                catch (Exception e) when (!ct.IsCancellationRequested && e is (HttpRequestException or TaskCanceledException))
                {
                    problem = e is TaskCanceledException ? "no response" : e.Message;
                }
                if (attempt == 4) throw new HttpRequestException($"The elevation service is not responding ({problem}).");
                await Task.Delay(1500 * attempt, ct);
            }
            progress((double)res.Count / pts.Count);
            await Task.Delay(1050, ct); // the service allows one request per second
        }
        return [.. res];
    }

    sealed record Reply(Row[]? Results);
    sealed record Row(double? Elevation);
}
