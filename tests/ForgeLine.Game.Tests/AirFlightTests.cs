using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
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
    public void ItTurnsRoundForANewOrderOnItsWayOverTheBorder()
    {
        var match = new Match();
        EntityId unit = match.Fly(Base, Tank, 40);
        match.Follow(unit, AircraftStep.Leaving, 60);
        Vector3 target = Base + new Vector3(600, 0, -900);
        Order(match, [unit], new MoveShape { Flight = FlightOrderKind.Strike }, target);
        Assert.Single(Passes(match, [unit], target, 120));
        match.Follow(unit, AircraftStep.Leaving, 60);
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

    [Theory]
    [InlineData(false, 900, 700, null)]
    [InlineData(true, -900, -600, null)]
    [InlineData(true, 500, -900, 1.2f)]
    public void ThePreviewShowsWhatTheFlightDoes(bool ground, float x, float z, float? heading)
    {
        var match = new Match();
        match.Field(Base);
        EntityId[] units = ground ? Ready(match, 3) : [.. Enumerable.Range(0, 3).Select(index => match.Fly(Base + new Vector3(index * 300 - 300, 0, -700), Tank, 40))];
        Vector3 target = Base + new Vector3(x, 0, z);
        FlightOrderKind kind = heading.HasValue ? FlightOrderKind.AttackRun : FlightOrderKind.Strike;
        FlightForecast shown = Assert.Single(match.Flights.Preview(match.Entities, units, kind, default, target, heading));
        SimulationTick now = match.Now;
        Order(match, units, new MoveShape(heading) { Flight = kind }, target);
        match.Run(2);
        AirFlight flight = FlightOf(match, units[0]);
        Assert.InRange((flight.Due.Value - now.Value) / 20.0 - shown.Seconds!.Value, 0, 1.5);
        Assert.InRange(MathF.Abs(GroundMovementState.NormalizeAngle(flight.Heading - shown.Heading!.Value)), 0, .01f);
        // Every aircraft flies along the line that the player saw. Before that it may fly circles until it is time.
        float widest = 0;
        for (int tick = 0; tick < 200 * Second && units.Any(unit => match.Entities.TryGetComponent(unit, out FlightMember member) && member.Step != FlightMemberStep.Passed); tick++)
        {
            match.Run(1);
            for (int index = 0; index < units.Length; index++)
                if (match.Of(units[index]).Step == AircraftStep.Free && match.Entities.TryGetComponent(units[index], out FlightMember member) && member.Step == FlightMemberStep.Flying && member.Attack - member.Travelled < 500)
                    widest = MathF.Max(widest, shown.Aircraft[index].Way.Min(point => Flat(point, match.Position(units[index]))));
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"{shown.Seconds:0.0} s, widest {widest:0.0} m");
        Assert.InRange(widest, 0, 30);
        Assert.All(shown.Aircraft, static one => Assert.True(!one.FillsUpFirst && !one.IsOutOfReach && one.Back.Length > 1));
        Assert.Equal(0, shown.Orbit);
    }

    [Fact]
    public void ThePreviewWarnsBeforeTheOrder()
    {
        var match = new Match();
        EntityId field = match.Field(Base);
        EntityId full = match.Fly(Base + new Vector3(0, 0, -600), Tank, 40), empty = match.Fly(Base + new Vector3(200, 0, -600), 70, 40);
        FlightForecast shown = Assert.Single(match.Flights.Preview(match.Entities, [full, empty], FlightOrderKind.Strike, default, new(600, 0, 600), null));
        Assert.Equal([false, true], shown.Aircraft.Select(static one => one.FillsUpFirst));
        Assert.Null(shown.Seconds);
        Assert.True(Flat(shown.Aircraft[1].Way[0], match.Entities.GetComponent<WorldTransform>(field).Position) < 260);
        Assert.True(Assert.Single(match.Flights.Preview(match.Entities, [full], FlightOrderKind.Strike, default, new(-12_000, 0, 600), null)).Aircraft[0].IsOutOfReach);

        // Two flights of four and one.
        EntityId[] more = [full, .. Enumerable.Range(0, 4).Select(index => match.Fly(Base + new Vector3(index * 80, 0, 500), Tank, 40))];
        Assert.Equal([4, 1], match.Flights.Preview(match.Entities, more, FlightOrderKind.Patrol, default, new(600, 0, 600), null).Select(static flight => flight.Aircraft.Count));

        FlightForecast patrol = Assert.Single(match.Flights.Preview(match.Entities, [full], FlightOrderKind.Patrol, default, new(900, 0, 900), null));
        Order(match, [full], new MoveShape { Flight = FlightOrderKind.Patrol }, new(900, 0, 900));
        int stayed = 0;
        for (int tick = 0; tick < 300 * Second && match.Of(full).Step == AircraftStep.Free; tick++)
        {
            match.Run(1);
            if (match.Entities.TryGetComponent(full, out FlightMember member) && member.Step == FlightMemberStep.Flying) stayed++;
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"stays {stayed / 20.0:0} s, shown {patrol.StationSeconds:0} s");
        Assert.InRange(stayed / 20.0, patrol.StationSeconds!.Value - 10, patrol.StationSeconds.Value + 40);
    }

    [Fact]
    public void OrdinaryAttacksBecomeFlights()
    {
        var match = new Match();
        match.Field(Base);
        EntityId[] units = [match.Fly(Base + new Vector3(0, 0, -600), Tank, 40), match.Fly(Base + new Vector3(200, 0, -600), Tank, 40)];
        var move = new AttackMoveCommand(Blue, units, new(700, 0, 900), match.Now);
        match.Simulation.SubmitCommand(move, match.Now.Next());
        match.Run(2);
        Assert.Equal((2, 0), (move.AcceptedTargetCount, move.RejectedTargetCount));
        Assert.Equal((FlightOrderKind.Patrol, new Vector3(700, 0, 900)), (FlightOf(match, units[0]).Kind, FlightOf(match, units[1]).Place));
        EntityId enemy = match.Fly(new(500, 0, 2000), Tank, 40);
        match.Entities.SetComponent(enemy, new Combatant(new FactionId(2)));
        match.Intelligence.BeginTick(match.Now.Next());
        match.Intelligence.Observe(new FactionId(1), enemy, new IntelligenceSignature(new FactionId(2), identityKey: 1), match.Position(enemy), IntelligenceState.Identified, match.Now.Next(), isAir: true);
        match.Simulation.SubmitCommand(new AttackCommand(Blue, units, enemy, match.Now), match.Now.Next());
        match.Run(2);
        Assert.Equal((FlightOrderKind.Strike, enemy), (FlightOf(match, units[0]).Kind, FlightOf(match, units[1]).Target));
        Assert.False(match.Entities.HasComponent<CombatOrderState>(units[0]) || match.Entities.HasComponent<CombatGroupMember>(units[0]));
    }

    [Fact]
    public void FlightsOfAMatchSurviveSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7716);
        MatchComposition basis = settings.Composition;
        var units = new EntityId[3];
        MatchComposition composition = basis with
        {
            Key = "flight-persistence",
            Content = basis.Content with { Units = new UnitDefinitionCatalog([.. basis.Content.Units.Definitions, AirfieldTests.TestAircraft]) },
            CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
            {
                var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
                if (start.Player != Blue) return result;
                Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position;
                for (int index = 0; index < units.Length; index++) units[index] = factory.Create(AirfieldTests.TestAircraft with { InitialFuelFraction = index == 1 ? 0.4 : 1, InitialAmmunitionFraction = 1 }, index == 0 ? (terrain.WorldBounds.Minimum + terrain.WorldBounds.Maximum) / 2 - MoveShape.Forward(-1.4f) * 360 : index == 1 ? place with { Z = terrain.WorldBounds.Maximum.Z - 150 } : place, Blue);
                return result;
            }
        };
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
        EntityRegistry entities = original.Simulation.Entities;
        void Run(int ticks) => original.Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);
        var gateway = new PlayerCommandGateway(original.Simulation, original.Services.BuildingCommands, original.BattlefieldRuntime.MatchStateEntity, 8,
            intelligence: original.Intelligence, weapons: original.Services.Weapons, artilleryWeapons: original.Services.ArtilleryWeapons);
        original.Simulation.RegisterTickObserver(gateway);
        AxisAlignedBounds map = original.Terrain.WorldBounds;
        Vector3 middle = ((map.Minimum + map.Maximum) / 2) with { Y = 0 };
        Send(PlayerActionRequest.SubmitFlight(units[..2], FlightOrderKind.AttackRun, middle, heading: -1.4f));
        Send(PlayerActionRequest.SubmitFlight(units[2..], FlightOrderKind.Escort, default, units[0]));
        Send(PlayerActionRequest.SubmitFlight(units[..2], FlightOrderKind.Patrol, middle + new Vector3(150, 0, 80)) with { AppendOrders = true });
        Assert.Equal((FlightOrderKind.AttackRun, FlightStage.Preparing), (Of(units[1]).Kind, Of(units[1]).Stage));
        Assert.Equal((FlightOrderKind.Escort, units[0]), (Of(units[2]).Kind, Of(units[2]).Target));

        // The second one has too little fuel, so the first one waits for it.
        var seen = new List<FlightStage>();
        double due = 0, passed = 0;
        for (int tick = 0; tick < 400 * Second && !seen.Contains(FlightStage.OnStation); tick++)
        {
            // The second task begins when each of them has filled up again.
            if (units[..2].Select(Of).FirstOrDefault(flight => flight.Kind != FlightOrderKind.None && !seen.Contains(flight.Stage)) is { Kind: not FlightOrderKind.None } next) { seen.Add(next.Stage); Same(); }
            AirFlight flight = Of(units[0]);
            if (flight.Kind == FlightOrderKind.AttackRun && flight.IsScheduled) due = flight.Due.Value / 20.0;
            foreach (EntityId unit in units[..2])
                if (due > 0 && Flat(entities.GetComponent<WorldTransform>(unit).Position, middle) is var distance && distance < 15 && passed == 0) passed = original.Simulation.CurrentTick.Value / 20.0;
            Run(1);
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"{string.Join(", ", seen)}; due {due:0.0} s, passed {passed:0.0} s");
        Assert.Equal([FlightStage.Preparing, FlightStage.Forming, FlightStage.Approach, FlightStage.Attack, FlightStage.OnStation], seen);
        Assert.InRange(passed - due, -2, 2);

        AirFlight Of(EntityId unit) => entities.TryGetComponent(unit, out FlightMember member) ? entities.GetComponent<AirFlight>(member.Flight) : default;

        void Send(PlayerActionRequest request)
        {
            Assert.True(PlayerActionRequestDispatcher.TryDispatch(request, Blue, gateway, original.Simulation.CurrentTick, out PlayerCommandSubmissionReceipt receipt));
            Assert.True(receipt.Accepted);
            Run(2);
        }

        void Same()
        {
            MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
            MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
            using var restored = MatchPersistenceService.Restore(save, Resolve);
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
            Run(20);
            restored.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
            Assert.Equal(MatchAuthoritativeSnapshot.Capture(original).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        }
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
