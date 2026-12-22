using System.Globalization;
using SoundMonitor.Core;

namespace SoundMonitor.Web;

public enum AlarmState { New, Going, Confirmed, False }

public sealed class Alarm
{
    public required int Id { get; init; }
    public required DateTime At { get; init; }
    public required Outcome Outcome { get; init; }
    public required Priority Priority { get; init; }
    public required Synth.Shot Truth { get; init; }
    public Team? Team { get; init; }
    public double? TeamM { get; init; }
    public AlarmState State { get; set; }
    public double? ErrorM => Outcome.Fix?.At.To(Truth.At);
}

/// <summary>One site in operation: relief, calculation and alarms. Alarms are kept in memory only.</summary>
public sealed class Watch
{
    public Site Site { get; internal set; }
    public Pipeline Pipeline { get; }
    public Planner Planner { get; }
    internal List<Alarm> Alarms { get; } = [];

    public Watch(Site s)
    {
        Site = s;
        Pipeline = new(new Terrain(s.Heights, s.ZoneHalf, s.Around.LossDbPerKm()));
        Planner = new(Pipeline);
    }
}

/// <summary>All sites and the one that is currently open.</summary>
public sealed class Station
{
    readonly Lock _lock = new();
    readonly SiteStore _store;
    readonly List<Watch> _all;
    Watch _active;
    int _next;

    public event Action? Changed;

    public Station(SiteStore store)
    {
        _store = store;
        _all = [.. store.Load().Select(s => new Watch(s))];
        if (_all.Count == 0)
        {
            var demo = Site.Create("Example: hilly forest", null, 1500, Surroundings.Forest, Purpose.Poaching, Terrain.Hills());
            store.Save(demo);
            _all.Add(new(demo));
        }
        _active = _all[0];
    }

    public Watch Active { get { lock (_lock) return _active; } }
    public IReadOnlyList<Site> Sites { get { lock (_lock) return [.. _all.Select(w => w.Site)]; } }
    public IReadOnlyList<Alarm> Alarms { get { lock (_lock) return [.. _active.Alarms]; } }

    public void Open(string id) => Do(() => _active = _all.Find(w => w.Site.Id == id) ?? _active);

    public void Add(Site s)
    {
        var w = new Watch(s);
        Do(() => { _store.Save(s); _all.Add(w); _active = w; });
    }

    public void Remove(string id) => Do(() =>
    {
        if (_all.Count < 2) return;
        _store.Delete(id);
        _all.RemoveAll(w => w.Site.Id == id);
        if (_active.Site.Id == id) _active = _all[0];
    });

    public void Update(string siteId, Func<Site, Site> change) => Do(() =>
    {
        if (_all.Find(w => w.Site.Id == siteId) is not { } w) return;
        w.Site = change(w.Site);
        _store.Save(w.Site);
    });

    public void Move(string siteId, string kind, string id, Pt to)
    {
        var at = Active.Pipeline.Terrain.Clamp(to);
        Update(siteId, s => kind == "team"
            ? s with { Teams = [.. s.Teams.Select(t => t.Name == id ? t with { At = at } : t)] }
            : s with { Sensors = [.. s.Sensors.Select(q => q.Id == id ? q with { At = at } : q)] });
    }

    public async Task<Alarm?> Simulate(SoundKind kind, Pt at)
    {
        var w = Active;
        var site = w.Site;
        var shot = new Synth.Shot(kind, w.Pipeline.Terrain.Clamp(at), site.Weather, Random.Shared.NextDouble() * 360, Random.Shared.Next());
        // real sound travels for a few seconds, so the alarm also arrives with a delay
        var work = Task.Run(() => w.Pipeline.Run(shot, site.Sensors));
        await Task.WhenAll(work, Task.Delay(2600));
        if (work.Result is not { } o) return null;

        var place = o.Fix?.At ?? site.Sensors.First(s => s.Id == o.NearestSensor).At;
        var team = site.Teams.MinBy(t => t.At.To(place));
        Alarm? alarm = null;
        Do(() =>
        {
            alarm = new()
            {
                Id = ++_next, At = DateTime.Now, Outcome = o, Truth = shot, Priority = site.Rules.GetValueOrDefault(o.Class, Priority.Check),
                Team = team, TeamM = team?.At.To(place)
            };
            w.Alarms.Insert(0, alarm);
            if (w.Alarms.Count > 200) w.Alarms.RemoveAt(200);
        });
        return alarm;
    }

    public void Set(int id, AlarmState state) => Do(() => { if (_active.Alarms.Find(a => a.Id == id) is { } a) a.State = state; });
    public void Clear() => Do(_active.Alarms.Clear);

    void Do(Action a)
    {
        lock (_lock) a();
        Changed?.Invoke();
    }
}

public static class Words
{
    static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-GB");

    public static string Name(this SoundClass c) => c switch
    {
        SoundClass.Gunshot => "Gunshot",
        SoundClass.Chainsaw => "Chainsaw",
        SoundClass.Vehicle => "Vehicle",
        SoundClass.Firecrackers => "Probably firecrackers",
        SoundClass.Thunder => "Thunder",
        _ => "Unknown sound"
    };

    public static string Name(this SoundKind k) => k switch
    {
        SoundKind.Rifle => "Rifle",
        SoundKind.Suppressed => "Suppressed rifle",
        SoundKind.Chainsaw => "Chainsaw",
        SoundKind.Vehicle => "Vehicle",
        SoundKind.Firecrackers => "Firecrackers",
        _ => "Thunder"
    };

    public static string Name(this Purpose p) => p switch
    {
        Purpose.Poaching => "Poaching",
        Purpose.Logging => "Illegal logging",
        Purpose.UrbanShots => "Urban gunfire",
        _ => "Guarding a facility or property"
    };

    public static string Name(this Core.Field.SourceKind k) => k switch
    {
        Core.Field.SourceKind.Chainsaw => "Chainsaw",
        Core.Field.SourceKind.Vehicle => "Vehicle",
        Core.Field.SourceKind.Gunshot => "Gunshot",
        Core.Field.SourceKind.Firecrackers => "Firecrackers",
        Core.Field.SourceKind.Clap => "Clap",
        Core.Field.SourceKind.ClockCheck => "Clock check",
        _ => "Silence"
    };

    public static string Name(this Core.Field.Verdict v) => v switch
    {
        Core.Field.Verdict.Go => "Go ahead",
        Core.Field.Verdict.Denser => "Denser network",
        Core.Field.Verdict.Stop => "Stop",
        _ => "Not measured"
    };

    public static string Name(this Surroundings s) => s switch { Surroundings.Forest => "Forest", Surroundings.Open => "Open terrain", _ => "Urban area" };
    public static string Name(this Priority p) => p switch { Priority.Urgent => "Urgent", Priority.Check => "Check", _ => "Log only" };
    public static string Name(this AlarmState s) => s switch { AlarmState.New => "New", AlarmState.Going => "Team on the way", AlarmState.Confirmed => "Confirmed", _ => "False" };

    public static string M(double? m) => m is null ? "–" : m < 1000 ? $"{Math.Round(m.Value):0} m" : (m.Value / 1000).ToString("0.0", En) + " km";
    public static string Pct(double v) => $"{v * 100:0}%";
    public static string Km(double zoneHalf) { var k = (2 * zoneHalf / 1000).ToString("0.#", En); return $"{k}×{k} km"; }

    /// <summary>Geographic coordinates, or metres from the centre when the site is not real.</summary>
    public static string Where(this Site s, Pt p)
    {
        if (s.Origin is { } o)
        {
            var (la, lo) = o.ToGeo(p);
            return string.Create(CultureInfo.InvariantCulture, $"{la:0.00000}, {lo:0.00000}");
        }
        return $"{Math.Abs(p.X):0} m {(p.X < 0 ? "west" : "east")}, {Math.Abs(p.Y):0} m {(p.Y < 0 ? "south" : "north")} of the centre";
    }

    public static string? MapLink(this Site s, Pt p) =>
        s.Origin is null ? null : "https://www.google.com/maps/search/?api=1&query=" + s.Where(p).Replace(" ", "");
}
