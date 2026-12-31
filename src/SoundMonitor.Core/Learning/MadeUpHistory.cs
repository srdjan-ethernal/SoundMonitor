namespace SoundMonitor.Core.Learning;

/// <summary>Eight made-up weeks at a site, to try the advice without waiting. The sounds go through the whole calculation, like any other.</summary>
public static class MadeUpHistory
{
    public const int Weeks = 8, BrokenDays = 14;

    public sealed record Past(DateTime At, Synth.Shot Shot, Outcome Outcome, Answer Answer);

    /// <summary>The sensor that goes deaf two weeks before the end, between the two places where most happens.</summary>
    public static string Broken(IReadOnlyList<Sensor> sensors, double zoneHalf) =>
        sensors.MinBy(s => s.At.To(Logging(zoneHalf)) + s.At.To(Poaching(zoneHalf)))!.Id;

    static Pt Logging(double half) => new(0.45 * half, 0.4 * half);
    static Pt Poaching(double half) => new(0.3 * half, -0.35 * half);

    public static List<Past> Make(Pipeline p, IReadOnlyList<Sensor> sensors, Weather w, double zoneHalf, DateTime now, int seed = 1)
    {
        var rnd = new Rng(seed);
        var plan = new List<(DateTime At, SoundKind Kind, Pt Where, bool Real)>();
        var first = now.Date.AddDays(-7 * Weeks);
        Pt Near(double x, double y, double spread) => new(x * zoneHalf + spread * rnd.Gauss(), y * zoneHalf + spread * rnd.Gauss());
        Pt Anywhere() => new((1.8 * rnd.NextDouble() - 0.9) * zoneHalf, (1.8 * rnd.NextDouble() - 0.9) * zoneHalf);
        for (var d = 0; d < 7 * Weeks; d++)
        {
            var day = first.AddDays(d);
            DateTime Hour(double from, double to) => day.AddHours(from + (to - from) * rnd.NextDouble());
            var weekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            // poachers, mostly on Friday and Saturday evenings
            if (day.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday && rnd.NextDouble() < 0.75) plan.Add((Hour(21, 23.5), SoundKind.Rifle, Near(Poaching(1).X, Poaching(1).Y, 110), true));
            // cutting with a permit, on working days in the morning
            if (!weekend && rnd.NextDouble() < 0.5) plan.Add((Hour(8, 12), SoundKind.Chainsaw, Near(-0.45, 0.35, 110), false));
            // cutting without one, in the evening
            if (rnd.NextDouble() < 0.28) plan.Add((Hour(19, 22), SoundKind.Chainsaw, Near(Logging(1).X, Logging(1).Y, 110), true));
            // everything else, anywhere and at any time
            if (rnd.NextDouble() < 0.3) plan.Add((Hour(0, 24), SoundKind.Rifle, Anywhere(), rnd.NextDouble() < 0.5));
            if (rnd.NextDouble() < 0.15) plan.Add((Hour(16, 23), SoundKind.Firecrackers, Anywhere(), false));
            if (rnd.NextDouble() < 0.15) plan.Add((Hour(0, 24), SoundKind.Vehicle, Anywhere(), rnd.NextDouble() < 0.3));
        }
        var broken = Broken(sensors, zoneHalf);
        var shots = plan.Where(x => x.At < now).OrderBy(x => x.At)
            .Select(x => (x.At, x.Real, Asked: rnd.NextDouble() < 0.85, Shot: new Synth.Shot(x.Kind, p.Terrain.Clamp(x.Where), w, 360 * rnd.NextDouble(), rnd.Next(int.MaxValue)))).ToList();
        return [.. shots.AsParallel().AsOrdered().WithDegreeOfParallelism(2).Select(x =>
        {
            var net = x.At > now.AddDays(-BrokenDays) ? [.. sensors.Where(s => s.Id != broken)] : sensors;
            var o = p.Run(x.Shot, net);
            // teams do not always get to answer
            return o is null ? null : new Past(x.At, x.Shot, o, !x.Asked ? Answer.None : x.Real ? Answer.Real : Answer.False);
        }).OfType<Past>()];
    }
}
