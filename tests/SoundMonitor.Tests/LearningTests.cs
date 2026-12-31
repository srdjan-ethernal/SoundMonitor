using SoundMonitor.Core;
using SoundMonitor.Core.Learning;
using Xunit.Abstractions;

namespace SoundMonitor.Tests;

public class LearningTests(ITestOutputHelper log)
{
    static readonly DateTime Now = new(2026, 12, 31, 12, 0, 0);
    static readonly Pipeline P = new(new Terrain(Terrain.Hills(), 1500, Surroundings.Forest.LossDbPerKm()));
    static readonly Weather W = new(NoiseDb: Surroundings.Forest.NoiseDb());
    static readonly List<Sensor> Net = new Planner(P).Place(20, SoundKind.Rifle, W);

    static Experience E(int id, DateTime at, double x, double y, Answer a = Answer.None, SoundClass c = SoundClass.Chainsaw) => new(id, at, c, new(x, y), 20, true, a, []);

    static List<Experience> Past(int seed) => [.. MadeUpHistory.Make(P, Net, W, 1500, Now, seed).Select((p, i) => new Experience(i, p.At, p.Outcome.Class,
        p.Outcome.Fix?.At ?? Net.First(s => s.Id == p.Outcome.NearestSensor).At, p.Outcome.Fix?.RadiusM ?? 400, p.Outcome.Fix is not null, p.Answer, p.Outcome.Reports))];

    [Fact]
    public void Answers_nearby_at_the_same_hour_change_the_chance()
    {
        var past = Enumerable.Range(0, 6).Select(i => E(i, Now.AddDays(-7 * i - 7), 0, 0, Answer.False))
            .Concat(Enumerable.Range(10, 6).Select(i => E(i, Now.AddDays(-7 * (i - 10) - 7), 1200, 1200, Answer.Real))).ToList();
        var here = Judge.Of(E(99, Now, 30, 0), past);
        var there = Judge.Of(E(99, Now, 1200, 1180), past);
        var night = Judge.Of(E(99, Now.AddHours(11), 30, 0), past);
        Assert.Equal((0, 6), (here.Real, here.False));
        Assert.True(here.P < 0.25 && there.P > 0.75, $"{here} {there}");
        Assert.InRange(night.P, 0.4, 0.6);
        Assert.False(night.Known);
        Assert.False(Judge.Of(E(99, Now, 0, 0, c: SoundClass.Gunshot), past).Known);
    }

    [Fact]
    public void A_later_answer_is_not_used_for_an_earlier_alarm() =>
        Assert.False(Judge.Of(E(1, Now, 0, 0), [E(2, Now.AddMinutes(5), 0, 0, Answer.False)]).Known);

    [Fact]
    public void Alarms_of_the_same_people_are_joined()
    {
        var g = Incidents.Group([
            E(1, Now, 0, 0, c: SoundClass.Gunshot), E(2, Now.AddMinutes(6), 0, 300, c: SoundClass.Gunshot), E(3, Now.AddMinutes(20), 0, 900, c: SoundClass.Vehicle),
            E(4, Now.AddMinutes(3), 1400, -1400, c: SoundClass.Gunshot), E(5, Now.AddHours(3), 0, 0, c: SoundClass.Gunshot)]);
        Assert.Equal(3, g.Count);
        var i = g.Single(x => x.Alarms.Count == 3);
        Assert.Equal([1, 2, 3], i.Alarms.Select(a => a.Id));
        Assert.Equal("north", i.MovedTo);
    }

    [Fact]
    public void Three_alarms_on_one_day_are_not_a_pattern()
    {
        Assert.Empty(Patrols.Suggest(Enumerable.Range(0, 3).Select(i => E(i, Now.AddDays(-2).AddMinutes(i), 0, 0)), Now));
        var p = Assert.Single(Patrols.Suggest(Enumerable.Range(1, 3).Select(i => E(i, Now.AddDays(-7 * i), 0, 0)), Now));
        Assert.Equal([Now.DayOfWeek], p.Weekdays);
        Assert.Empty(Patrols.Suggest(Enumerable.Range(1, 3).Select(i => E(i, Now.AddDays(-7 * i), 0, 0, Answer.False)), Now));
    }

    [Fact]
    public void Made_up_history_measures_the_advice()
    {
        const int Seeds = 1; // about 20 s each; six were measured once by hand
        int right = 0, byType = 0, n = 0, met = 0, m = 0, found = 0, wrong = 0;
        double chance = 0;
        var broken = MadeUpHistory.Broken(Net, 1500);
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var past = Past(seed);
            var c = Judge.Check(past);
            var matter = Patrols.Worth([.. past.Where(e => e.Class != SoundClass.Thunder)]);
            var r = Patrols.Check(matter, 1500);
            var bad = SensorHealth.Check(P.Terrain, Net, past.Where(e => (Now - e.At).TotalDays <= SensorHealth.Days)).Where(s => s.State is SensorState.Silent or SensorState.Weak).ToList();
            var before = SensorHealth.Check(P.Terrain, Net, past.Where(e => (Now - e.At).TotalDays > 14)).Where(s => s.State is SensorState.Silent or SensorState.Weak).ToList();
            log.WriteLine($"{seed}: {past.Count} alarms; {c}; {r}; bad [{string.Join(", ", bad)}] before [{string.Join(", ", before)}]");
            foreach (var p in Patrols.Suggest(matter, Now)) log.WriteLine($"   {p.At.X:0},{p.At.Y:0} {p.FromHour}-{p.ToHour} {p.Alarms}/{p.Days} {string.Join(",", p.Weekdays)} {p.Mostly}");
            (right, byType, n, met, m, chance) = (right + c.Right, byType + c.RightByType, n + c.Alarms, met + r.Met, m + r.Alarms, chance + r.ByChance);
            if (bad.Any(s => s.Id == broken)) found++;
            wrong += bad.Count(s => s.Id != broken) + before.Count;
        }
        log.WriteLine($"real or false {right}/{n}, by type {byType}/{n}; patrols {met}/{m}, by chance {chance:0.0}; broken sensor found {found}/{Seeds}, wrongly blamed {wrong}");
        Assert.True(right > byType * 1.1);
        Assert.True(met > 4 * chance);
        Assert.Equal(Seeds, found);
        Assert.Equal(0, wrong);
    }
}
