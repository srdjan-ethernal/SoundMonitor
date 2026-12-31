using System.Globalization;
using SoundMonitor.Core;
using SoundMonitor.Core.Learning;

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
    /// <summary>What it really was, if the team said that the recognised type was wrong.</summary>
    public SoundClass? Was { get; set; }
    /// <summary>Taken off the list by the control room. The advice still learns from it.</summary>
    public bool Cleared { get; set; }
    /// <summary>From the made-up history, not from sounds played by somebody.</summary>
    public bool MadeUp { get; init; }
    public double? ErrorM => Outcome.Fix?.At.To(Truth.At);
}

/// <summary>One site in operation: relief, calculation and alarms, the latest first.</summary>
public sealed class Watch
{
    public Site Site { get; internal set; }
    public Pipeline Pipeline { get; }
    public Planner Planner { get; }
    internal List<Alarm> Alarms { get; }

    public Watch(Site s, List<Alarm> alarms)
    {
        Site = s;
        Alarms = alarms;
        Pipeline = new(new Terrain(s.Heights, s.ZoneHalf, s.Around.LossDbPerKm()));
        Planner = new(Pipeline);
    }
}

/// <summary>All sites and the one that is currently open.</summary>
public sealed class Station
{
    readonly Lock _lock = new();
    const int Keep = 2000;
    readonly SiteStore _store;
    readonly HistoryStore _history;
    readonly List<Watch> _all;
    Watch _active;
    int _next;

    public event Action? Changed;

    public Station(SiteStore store, HistoryStore history)
    {
        (_store, _history) = (store, history);
        _all = [.. store.Load().Select(s => new Watch(s, history.Load(s.Id)))];
        if (_all.Count == 0)
        {
            var demo = Site.Create("Example: hilly forest", null, 1500, Surroundings.Forest, Purpose.Poaching, Terrain.Hills());
            store.Save(demo);
            _all.Add(new(demo, []));
        }
        _active = _all[0];
        _next = _all.SelectMany(w => w.Alarms).Select(a => a.Id).DefaultIfEmpty().Max();
    }

    public Watch Active { get { lock (_lock) return _active; } }
    public IReadOnlyList<Site> Sites { get { lock (_lock) return [.. _all.Select(w => w.Site)]; } }
    /// <summary>Alarms on the list of the open site.</summary>
    public IReadOnlyList<Alarm> Alarms { get { lock (_lock) return [.. _active.Alarms.Where(a => !a.Cleared && !a.MadeUp).Take(200)]; } }
    /// <summary>Everything the open site remembers, also what was cleared from the list.</summary>
    public IReadOnlyList<Alarm> History { get { lock (_lock) return [.. _active.Alarms]; } }

    public void Open(string id) => Do(() => _active = _all.Find(w => w.Site.Id == id) ?? _active);

    public void Add(Site s)
    {
        var w = new Watch(s, []);
        Do(() => { _store.Save(s); _all.Add(w); _active = w; });
    }

    public void Remove(string id) => Do(() =>
    {
        if (_all.Count < 2) return;
        _store.Delete(id);
        _history.Delete(id);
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
        var work = Task.Run(() => w.Pipeline.Run(shot, site.Working));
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
            if (w.Alarms.Count > Keep) w.Alarms.RemoveAt(Keep);
            _history.Save(site.Id, w.Alarms);
        });
        return alarm;
    }

    /// <param name="was">What it really was, if the recognised type was wrong.</param>
    public void Set(int id, AlarmState state, SoundClass? was = null) => Do(() =>
    {
        if (_all.Find(w => w.Alarms.Exists(a => a.Id == id)) is not { } w) return;
        var a = w.Alarms.Find(a => a.Id == id)!;
        (a.State, a.Was) = (state, was ?? a.Was);
        _history.Save(w.Site.Id, w.Alarms);
    });

    public void Clear() => Do(() =>
    {
        _active.Alarms.ForEach(a => a.Cleared = true);
        _history.Save(_active.Site.Id, _active.Alarms);
    });

    /// <summary>Simulation only: the sensor stops hearing, or hears again.</summary>
    public void Break(string sensor) => Update(Active.Site.Id, s => s with { Broken = s.Broken?.Contains(sensor) == true ? [.. s.Broken.Where(b => b != sensor)] : [.. s.Broken ?? [], sensor] });

    public async Task AddMadeUp()
    {
        var w = Active;
        var site = w.Site;
        var past = await Task.Run(() => MadeUpHistory.Make(w.Pipeline, site.Sensors, site.Weather, site.ZoneHalf, DateTime.Now));
        Do(() =>
        {
            w.Alarms.RemoveAll(a => a.MadeUp);
            w.Alarms.AddRange(past.Select(p => new Alarm
            {
                Id = ++_next, At = p.At, Outcome = p.Outcome, Truth = p.Shot, Priority = site.Rules.GetValueOrDefault(p.Outcome.Class, Priority.Check), MadeUp = true,
                State = p.Answer switch { Answer.Real => AlarmState.Confirmed, Answer.False => AlarmState.False, _ => AlarmState.New }
            }));
            w.Alarms.Sort((a, b) => b.At.CompareTo(a.At));
            _history.Save(site.Id, w.Alarms);
        });
    }

    public void RemoveMadeUp() => Do(() =>
    {
        _active.Alarms.RemoveAll(a => a.MadeUp);
        _history.Save(_active.Site.Id, _active.Alarms);
    });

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

    /// <summary>What the model hears, in a few lower-case words.</summary>
    public static string Hears(Core.Recognition.Scores s) => (s.OnlyAnimal ? "animal" : s.Class == SoundClass.Unknown ? s.Top + " (unsure)" : s.Class.Name()).ToLowerInvariant();

    public static string Name(this Core.Field.Truth t) => t switch
    {
        Core.Field.Truth.Animal => "Animal",
        Core.Field.Truth.Other => "Something else",
        Core.Field.Truth.CannotTell => "Cannot tell",
        _ => t.ToString()
    };

    public static string Name(this Core.Recognition.Trust t) => t switch
    {
        Core.Recognition.Trust.Confirmed => "Confirmed",
        Core.Recognition.Trust.Unsure => "Unsure",
        Core.Recognition.Trust.Doubtful => "Doubtful",
        Core.Recognition.Trust.MaybeChainsaw => "Maybe a chainsaw",
        Core.Recognition.Trust.MaybeAnimal => "Maybe an animal",
        _ => "No opinion"
    };

    public static string Name(this Surroundings s) => s switch { Surroundings.Forest => "Forest", Surroundings.Open => "Open terrain", _ => "Urban area" };
    public static string Name(this Priority p) => p switch { Priority.Urgent => "Urgent", Priority.Check => "Check", _ => "Log only" };
    public static string Name(this AlarmState s) => s switch { AlarmState.New => "New", AlarmState.Going => "Team on the way", AlarmState.Confirmed => "Confirmed", _ => "False" };

    public static string M(double? m) => m is null ? "–" : m < 1000 ? $"{Math.Round(m.Value):0} m" : (m.Value / 1000).ToString("0.0", En) + " km";
    public static string Span(double s) => s < 90 ? $"{s:0} seconds" : (s / 60).ToString("0", En) + " minutes";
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
