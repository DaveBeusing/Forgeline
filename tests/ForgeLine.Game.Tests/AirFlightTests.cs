using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;
using Match = ForgeLine.Game.Tests.AirfieldTests.Match;

namespace ForgeLine.Game.Tests;

public sealed class AirFlightTests
{
    private const int Second = 20;
    private const double Tank = 240;
    private static readonly PlayerId Blue = new(1);
    private static readonly Vector3 Base = new(1500, 0, 1800);

    [Theory]
    [InlineData(1, 700, -900)]
    [InlineData(2, -1000, 300)]
    [InlineData(4, 900, 700)]
    [InlineData(4, -200, -500)]
    [InlineData(3, 0, -1500)]
    public void AStrikeFromTheGroundIsOnTimeAndEveryoneComesHome(int count, float x, float z)
    {
        var match = new Match();
        match.Field(Base);
        EntityId[] units = Ready(match, count);
        Vector3 target = Base + new Vector3(x, 0, z);
        Order(match, units, new MoveShape { Flight = FlightOrderKind.Strike }, target);
        match.Run(2);
        AirFlight flight = FlightOf(match, units[0]);
        Assert.True(flight.IsScheduled);
        SimulationTick due = flight.Due;
        List<(EntityId Unit, double Time, float Miss)> passes = Passes(match, units, target, 240);
        Assert.Equal(count, passes.Count);
        TestContext.Current.TestOutputHelper!.WriteLine($"due {(due.Value - 1) / 20.0:0.0} s: " + string.Join(", ", passes.Select(pass => $"{pass.Time - due.Value / 20.0:0.00} s {pass.Miss:0.0} m")));
        for (int index = 0; index < count; index++)
        {
            Assert.InRange(passes[index].Time - due.Value / 20.0 - index * FlightPlanner.IntervalSeconds, -1, 1);
            Assert.InRange(passes[index].Miss, 0, 8);
        }

        foreach (EntityId unit in units) match.Follow(unit, AircraftStep.Ready, 400);
        Assert.All(units, unit => Assert.False(match.Entities.HasComponent<FlightMember>(unit)));
        Assert.Equal(0, match.Entities.GetComponentCount<AirFlight>());
    }

    [Fact]
    public void ManyStrikesFromTheAirArePunctualToo()
    {
        var random = new Random(11);
        double worst = 0, widest = 0;
        for (int round = 0; round < 12; round++)
        {
            var match = new Match();
            match.Field(Base);
            EntityId[] units = [.. Enumerable.Range(0, 1 + round % 4).Select(index => match.Fly(new(900 + random.Next(1200), 0, 900 + random.Next(1200)), Tank, 40))];
            match.Run(random.Next(60));
            Vector3 target = new(400 + random.Next(2200), 0, 400 + random.Next(2200));
            float? heading = round % 3 == 0 ? random.NextSingle() * 6 - 3 : null;
            Order(match, units, new MoveShape(heading) { Flight = heading.HasValue ? FlightOrderKind.AttackRun : FlightOrderKind.Strike }, target);
            match.Run(2);
            double due = FlightOf(match, units[0]).Due.Value / 20.0;
            List<(EntityId Unit, double Time, float Miss)> passes = Passes(match, units, target, 200);
            Assert.Equal(units.Length, passes.Count);
            TestContext.Current.TestOutputHelper!.WriteLine($"{units.Length} to {target}, {heading}: " + string.Join(", ", passes.Select((pass, index) => $"{pass.Time - due - index * 2.5:0.00} s {pass.Miss:0.0} m")));
            worst = Math.Max(worst, passes.Select((pass, index) => Math.Abs(pass.Time - due - index * FlightPlanner.IntervalSeconds)).Max());
            widest = Math.Max(widest, passes.Max(static pass => pass.Miss));
        }

        Assert.InRange(worst, 0, 2);
        Assert.InRange(widest, 0, 12);
    }

    [Fact]
    public void AnAttackRunKeepsTheDirection()
    {
        var match = new Match();
        match.Field(Base);
        EntityId[] units = Ready(match, 2);
        Vector3 target = Base + new Vector3(-700, 0, -300);
        Order(match, units, new MoveShape(1.2f) { Flight = FlightOrderKind.AttackRun }, target);
        var headings = new Dictionary<EntityId, float>();
        for (int tick = 0; tick < 200 * Second; tick++)
        {
            match.Run(1);
            foreach (EntityId unit in units) if (Flat(match.Position(unit), target) < 5) headings.TryAdd(unit, match.Flight(unit).HeadingRadians);
        }

        Assert.Equal(2, headings.Count);
        Assert.All(headings.Values, heading => Assert.InRange(MathF.Abs(GroundMovementState.NormalizeAngle(heading - 1.2f)), 0, 0.1f));
    }

    [Fact]
    public void APatrolStaysUntilTheFuelRunsLow()
    {
        var match = new Match();
        match.Field(Base);
        EntityId[] units = Ready(match, 2);
        Vector3 area = Base + new Vector3(-900, 0, -500);
        Order(match, units, new MoveShape { Flight = FlightOrderKind.Patrol }, area);
        for (int tick = 0; tick < 120 * Second && !(match.Entities.TryGetComponent(units[0], out FlightMember member) && member.Step == FlightMemberStep.Flying); tick++) match.Run(1);
        match.Run(25 * Second);
        Assert.Equal(FlightStage.OnStation, FlightOf(match, units[0]).Stage);
        for (int tick = 0; tick < 60 * Second; tick++)
        {
            match.Run(1);
            foreach (EntityId unit in units) Assert.InRange(Flat(match.Position(unit), area), 200, 560);
        }

        // They fly opposite each other.
        Assert.InRange(Flat(match.Position(units[0]), match.Position(units[1])), 600, 900);
        foreach (EntityId unit in units) match.Follow(unit, AircraftStep.Ready, 300);
        Assert.True(match.Fuel(units[0]) > 200);
        Assert.Equal(0, match.Entities.GetComponentCount<AirFlight>());
    }

    [Fact]
    public void AnEscortFollowsItsUnitAndEndsWithIt()
    {
        var match = new Match();
        match.Field(Base);
        EntityId unit = Ready(match, 1)[0], friend = match.Fly(Base + new Vector3(-600, 0, -600), Tank);
        Order(match, [friend], new MoveShape { Flight = FlightOrderKind.Patrol }, new(800, 0, 800));
        Order(match, [unit], new MoveShape { Flight = FlightOrderKind.Escort, FlightTarget = friend }, match.Position(friend));
        match.Run(2);
        match.Run(70 * Second);
        Assert.Equal(FlightStage.OnStation, FlightOf(match, unit).Stage);
        Assert.InRange(Flat(match.Position(unit), match.Position(friend)), 0, 600);
        match.Destroy(friend);
        match.Run(10);
        Assert.False(match.Entities.HasComponent<FlightMember>(unit));
        match.Follow(unit, AircraftStep.Ready, 300);
    }

    [Fact]
    public void AFlightCanBeStoppedOrSentToAnotherTargetInTheAir()
    {
        var match = new Match();
        match.Field(Base);
        EntityId[] units = Ready(match, 2);
        Order(match, units, new MoveShape { Flight = FlightOrderKind.Strike }, Base + new Vector3(0, 0, -1500));
        foreach (EntityId unit in units) match.Follow(unit, AircraftStep.Free, 90);
        match.Run(3 * Second);
        Vector3 other = Base + new Vector3(-900, 0, 200);
        Order(match, units, new MoveShape { Flight = FlightOrderKind.Strike }, other);
        match.Run(2);
        Assert.Equal(1, match.Entities.GetComponentCount<AirFlight>());
        double due = FlightOf(match, units[0]).Due.Value / 20.0;
        List<(EntityId Unit, double Time, float Miss)> passes = Passes(match, units, other, 100);
        Assert.Equal(2, passes.Count);
        Assert.InRange(passes[0].Time - due, -2, 2);

        Order(match, units, new MoveShape { Flight = FlightOrderKind.Patrol }, other);
        match.Run(5 * Second);
        match.Simulation.SubmitCommand(new StopMovementCommand(Blue, units, match.Now), match.Now.Next());
        match.Run(2);
        Assert.All(units, unit => Assert.False(match.Entities.HasComponent<FlightMember>(unit)));
        foreach (EntityId unit in units) match.Follow(unit, AircraftStep.Ready, 300);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithoutItsBaseItFliesToAnotherOneOrOverTheBorder(bool other)
    {
        var match = new Match();
        EntityId field = match.Field(Base), second = other ? match.Field(new(700, 0, 700)) : default;
        match.Headquarters(50_000);
        EntityId unit = Ready(match, 1)[0];
        Assert.Equal(field, match.Of(unit).Field);
        Vector3 target = Base + new Vector3(600, 0, -900);
        Order(match, [unit], new MoveShape { Flight = FlightOrderKind.Strike }, target);
        match.Follow(unit, AircraftStep.Free, 90);
        match.Destroy(field);
        Assert.Single(Passes(match, [unit], target, 120));
        List<AircraftStep> steps = match.Follow(unit, other ? AircraftStep.Ready : AircraftStep.Away, 300);
        Assert.Contains(other ? AircraftStep.Queued : AircraftStep.Leaving, steps);
        if (other) Assert.Equal(second, match.Of(unit).Field);
    }

    [Fact]
    public void ItFillsUpFirstAndKeepsTheNextTarget()
    {
        var match = new Match();
        match.Field(Base);
        EntityId full = Ready(match, 1)[0], empty = match.Fly(Base + new Vector3(400, 0, -600), 90, 5);
        EntityId[] units = [full, empty];
        Vector3 first = Base + new Vector3(-700, 0, -700), next = Base + new Vector3(800, 0, -400);
        Order(match, units, new MoveShape { Flight = FlightOrderKind.Strike }, first);
        match.Simulation.SubmitCommand(new QueuedOrdersCommand(Blue, units, new QueuedUnitOrder(QueuedOrderKind.Move, next, EntityId.Invalid, FormationTemplate.Compact, match.Now, new MoveShape { Flight = FlightOrderKind.Strike }), QueuedOrderEdit.Append, false, match.Now, match.Intelligence), match.Now.Next());
        match.Run(5 * Second);
        Assert.True(match.Of(full).IsOnGround);
        Assert.False(FlightOf(match, full).IsScheduled);
        List<(EntityId Unit, double Time, float Miss)> passes = Passes(match, units, first, 400);
        Assert.Equal(2, passes.Count);
        Assert.InRange(passes[1].Time - passes[0].Time, 1.5, 3.5);
        match.Run(5 * Second);
        Assert.Equal(1, match.Entities.GetComponentCount<AirFlight>());
        Assert.Equal(next, FlightOf(match, empty).Place);
        passes = Passes(match, units, next, 400);
        Assert.Equal(2, passes.Count);
        foreach (EntityId unit in units) match.Follow(unit, AircraftStep.Ready, 300);
    }

    [Fact]
    public void SomebodyWhoIsShotDownDoesNotStopTheOthers()
    {
        var match = new Match();
        match.Field(Base);
        EntityId[] units = Ready(match, 3);
        Vector3 target = Base + new Vector3(-900, 0, -900);
        Order(match, units, new MoveShape { Flight = FlightOrderKind.Strike }, target);
        match.Follow(units[1], AircraftStep.Free, 90);
        match.Destroy(units[1]);
        Assert.Equal(2, Passes(match, [units[0], units[2]], target, 200).Count);
    }

    [Fact]
    public void ThePlanAvoidsKnownAirDefence()
    {
        var map = new AxisAlignedBounds(Vector3.Zero, new(3000, 400, 3000));
        FlightStart[] starts = [new(new(1500, 300), 0, 0, 72, 155)];
        Vector2 target = new(1500, 2200);
        FlightPlan open = FlightPlanner.Attack(starts, target, null, map, []);
        FlightThreat[] threats = [new(new(1500, 0, 1300), 400)];
        FlightPlan around = FlightPlanner.Attack(starts, target, null, map, threats), straight = FlightPlanner.Attack(starts, target, 0f, map, threats);
        Assert.True(open.Ways[0].Inside && around.Ways[0].Inside);
        Assert.True(straight.Exposed > 700, $"{straight.Exposed}");
        Assert.True(around.Exposed < straight.Exposed, $"{around.Exposed}");
        Assert.True(around.Seconds >= open.Seconds);
    }

    [Fact]
    public void OnlyWholeOrdersAreValid()
    {
        Assert.True(new MoveShape { Flight = FlightOrderKind.Strike }.IsValid);
        Assert.True(new MoveShape(1) { Flight = FlightOrderKind.AttackRun }.IsValid);
        Assert.False(new MoveShape { Flight = FlightOrderKind.AttackRun }.IsValid);
        Assert.False(new MoveShape { Flight = FlightOrderKind.Escort }.IsValid);
        Assert.False(new MoveShape(1) { Flight = FlightOrderKind.Patrol }.IsValid);
        Assert.False(new MoveShape { Flight = FlightOrderKind.Patrol, Hunt = true }.IsValid);
        Assert.False(new MoveShape { FlightTarget = new EntityId(3, 1) }.IsValid);
    }

    private static EntityId[] Ready(Match match, int count)
    {
        EntityId[] units = [.. Enumerable.Range(0, count).Select(index => match.Fly(Base + new Vector3(index * 60 - 90, 0, -700), Tank, 40))];
        foreach (EntityId unit in units) match.Serve(unit);
        for (int tick = 0; tick < 400 * Second && !units.All(unit => match.Of(unit).Step == AircraftStep.Ready); tick++) match.Run(1);
        Assert.All(units, unit => Assert.Equal(AircraftStep.Ready, match.Of(unit).Step));
        return units;
    }

    private static void Order(Match match, EntityId[] units, MoveShape shape, Vector3 place) =>
        match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, units, place, match.Now, shape: shape), match.Now.Next());

    private static AirFlight FlightOf(Match match, EntityId unit) => match.Entities.GetComponent<AirFlight>(match.Entities.GetComponent<FlightMember>(unit).Flight);

    /// <summary>When each aircraft is nearest to a place, in seconds, and how near that is.</summary>
    private static List<(EntityId Unit, double Time, float Miss)> Passes(Match match, EntityId[] units, Vector3 place, int seconds)
    {
        var nearest = units.ToDictionary(static unit => unit, static _ => (Time: 0.0, Miss: float.PositiveInfinity));
        var done = new List<(EntityId, double, float)>();
        for (int tick = 0; tick < seconds * Second && done.Count < units.Length; tick++)
        {
            match.Run(1);
            foreach (EntityId unit in units)
            {
                if (done.Exists(pass => pass.Item1 == unit)) continue;
                float distance = Flat(match.Position(unit), place);
                if (distance < nearest[unit].Miss) nearest[unit] = (match.Now.Value / 20.0, distance);
                else if (nearest[unit].Miss < 30 && distance > nearest[unit].Miss + 20) done.Add((unit, nearest[unit].Time, nearest[unit].Miss));
            }
        }

        return [.. done.OrderBy(static pass => pass.Item2)];
    }

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
}
