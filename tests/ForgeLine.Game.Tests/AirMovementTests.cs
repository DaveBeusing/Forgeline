using System.Diagnostics;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class AirMovementTests
{
    private const int TicksPerSecond = 20;
    private static readonly PlayerId LocalPlayer = new(1);

    // One flight model of each kind. They exist only here until the first real unit flies.
    internal static readonly AirMovement Hovering = new(maximumSpeed: 35, minimumSpeed: 0, acceleration: 8,
        turnRateRadiansPerSecond: 1.6f, climbRate: 9, radius: 4, separationMeters: 14, lowHeightMeters: 45,
        highHeightMeters: 120, fuelPerSecond: 0.5);
    internal static readonly AirMovement Forward = new(maximumSpeed: 100, minimumSpeed: 55, acceleration: 15,
        turnRateRadiansPerSecond: 0.6f, climbRate: 25, radius: 6, separationMeters: 24, lowHeightMeters: 60,
        highHeightMeters: 200, fuelPerSecond: 1.0);

    public static TheoryData<bool> BothKinds => [true, false];

    private static AirMovement Kind(bool hovers) => hovers ? Hovering : Forward;

    [Theory]
    [MemberData(nameof(BothKinds))]
    public void UnitReachesItsTargetAndWaitsThere(bool hovers)
    {
        var sky = new Sky(4096);
        EntityId unit = sky.Add(Kind(hovers), new(1000, 0, 1000));
        Vector3 target = new(2600, 0, 1900);
        sky.Order([unit], target);

        float nearest = float.PositiveInfinity;
        sky.RunUntilIdle(() => nearest = MathF.Min(nearest, Distance(sky.Position(unit), target)));
        Assert.True(nearest <= Kind(hovers).MaximumSpeed / TicksPerSecond, $"Nearest distance {nearest}");

        float farthest = 0;
        for (int tick = 0; tick < 60 * TicksPerSecond; tick++)
        {
            sky.Tick();
            farthest = MathF.Max(farthest, Distance(sky.Position(unit), target));
        }

        Assert.Equal(FlightStatus.Holding, sky.State(unit).Status);
        Assert.InRange(farthest, 0, hovers ? 2 : Forward.TurningRadiusMeters * 2.5f);
        if (!hovers) Assert.True(Horizontal(sky.State(unit).Velocity).Length() >= Forward.MinimumSpeed);
    }

    [Theory]
    [InlineData(40, 0)]
    [InlineData(-60, 20)]
    [InlineData(0, -150)]
    [InlineData(170, 170)]
    public void AircraftReachesTargetsInsideItsTurningCircle(float x, float z)
    {
        var sky = new Sky(4096);
        EntityId unit = sky.Add(Forward, new(2000, 0, 2000));
        for (int tick = 0; tick < 100; tick++) sky.Tick();
        Vector3 target = sky.Position(unit) + new Vector3(x, 0, z);
        sky.Order([unit], target);

        float nearest = float.PositiveInfinity;
        sky.RunUntilIdle(() => nearest = MathF.Min(nearest, Distance(sky.Position(unit), target)), 60 * TicksPerSecond);
        Assert.True(nearest <= Forward.MaximumSpeed / TicksPerSecond, $"Nearest distance {nearest}");
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public void UnitsFlyOverACathedralAndNotThroughIt(bool hovers)
    {
        AxisAlignedBounds cathedral = new(new(1950, 0, 1850), new(2096, 160, 2200)), house = new(new(900, 0, 1850), new(950, 39, 2200));
        var sky = new Sky(4096, null, cathedral, house);
        EntityId unit = sky.Add(Kind(hovers), new(400, 0, 2000));
        sky.Order([unit], new(3700, 0, 2010));
        bool over = false;
        sky.RunUntilIdle(() =>
        {
            Vector3 place = sky.Position(unit);
            if (place.X is > 850 and < 1000) Assert.InRange(place.Y, 39, Kind(hovers).LowHeightMeters + 1);
            if (place.X < 1950 || place.X > 2096 || place.Z < 1850 || place.Z > 2200) return;
            over = true;
            Assert.InRange(place.Y, 160, 230);
        });
        Assert.True(over);
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public void NothingLeavesTheMap(bool hovers)
    {
        var sky = new Sky(4096);
        EntityId[] units = [sky.Add(Kind(hovers), new(700, 0, 700)), sky.Add(Kind(hovers), new(3300, 0, 700)), sky.Add(Kind(hovers), new(2000, 0, 2000))];
        Vector3[] corners = [new(0, 0, 0), new(5000, 0, -300), new(4096, 0, 4096), new(-900, 0, 2000)];
        foreach (Vector3 corner in corners)
        {
            foreach (EntityId unit in units) sky.Order([unit], corner);
            for (int tick = 0; tick < 45 * TicksPerSecond; tick++)
            {
                sky.Tick();
                foreach (EntityId unit in units)
                {
                    Vector3 position = sky.Position(unit);
                    Assert.InRange(position.X, Kind(hovers).Radius + 0.5f, 4096 - Kind(hovers).Radius - 0.5f);
                    Assert.InRange(position.Z, Kind(hovers).Radius + 0.5f, 4096 - Kind(hovers).Radius - 0.5f);
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public void HeightFollowsTheOrderAndTheHills(bool hovers)
    {
        AirMovement movement = Kind(hovers);
        var sky = new Sky(4096, Hills);
        EntityId unit = sky.Add(movement, new(1200, 0, 1200));
        sky.Order([unit], new(2900, 0, 2900));
        float jump = 0, lowest = float.PositiveInfinity;
        for (int tick = 0; tick < 30 * TicksPerSecond; tick++)
        {
            Vector3 before = sky.Position(unit);
            sky.Tick();
            Vector3 after = sky.Position(unit);
            jump = MathF.Max(jump, MathF.Abs(after.Y - before.Y) * TicksPerSecond);
            lowest = MathF.Min(lowest, after.Y - Hills(after.X, after.Z));
        }

        Assert.True(lowest >= AirMovement.MinimumClearanceMeters + 4, $"Lowest height {lowest}");
        Assert.True(jump <= movement.ClimbRate + 0.1f, $"Fastest climb {jump}");

        sky.Submit(new SetFlightHeightCommand(LocalPlayer, [unit], FlightHeight.High, sky.Simulation.CurrentTick));
        sky.Submit(new SetFlightHeightCommand(new PlayerId(2), [unit], FlightHeight.Low, sky.Simulation.CurrentTick));
        for (int tick = 0; tick < 40 * TicksPerSecond; tick++) sky.Tick();
        Vector3 high = sky.Position(unit);
        Assert.True(high.Y - Hills(high.X, high.Z) >= movement.HighHeightMeters - 1, $"High flight at {high.Y - Hills(high.X, high.Z)}");
    }

    [Fact]
    public void GroupKeepsItsFormationAndTheSpeedOfTheSlowest()
    {
        var sky = new Sky(4096);
        AirMovement slow = new(20, 0, 8, 1.6f, 9, 4, 14, 45, 120, 0);
        EntityId[] units = [.. Enumerable.Range(0, 6).Select(index => sky.Add(index == 0 ? slow : Hovering, new(1000 + index * 20, 0, 1000)))];
        Vector3 target = new(1060, 0, 2200);
        sky.Order(units, target);
        float fastest = 0;
        sky.RunUntilIdle(() => fastest = MathF.Max(fastest, units.Max(unit => Horizontal(sky.State(unit).Velocity).Length())));

        Assert.InRange(fastest, 19, 20.1f);
        for (int tick = 0; tick < 30 * TicksPerSecond; tick++) sky.Tick();
        for (int first = 0; first < units.Length; first++)
        {
            Assert.InRange(Distance(sky.Position(units[first]), target), 0, 60);
            for (int second = 0; second < first; second++)
                Assert.True(Distance(sky.Position(units[first]), sky.Position(units[second])) > 13.5f, "Two units share one place.");
        }
    }

    [Fact]
    public void UnitsSentToOnePointSpreadOutAndSettle()
    {
        var sky = new Sky(4096);
        EntityId[] units = [.. Enumerable.Range(0, 12).Select(index => sky.Add(Hovering, new(1500 + index * 40, 0, 1500)))];
        foreach (EntityId unit in units) sky.Order([unit], new(2000, 0, 2000));
        sky.RunUntilIdle(limit: 120 * TicksPerSecond);
        for (int tick = 0; tick < 60 * TicksPerSecond; tick++) sky.Tick();

        Assert.All(units, unit => Assert.True(Horizontal(sky.State(unit).Velocity).Length() < 0.5f));
        Assert.True(SmallestGap(sky, units) >= 0);
        Assert.All(units, unit => Assert.InRange(Distance(sky.Position(unit), new(2000, 0, 2000)), 0, 80));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void TwoHundredUnitsCrossTheLargestMapWithoutACollision(int seed)
    {
        const float size = 8192;
        var random = new Random(seed);
        var sky = new Sky(size, Hills);
        var places = new List<Vector2>();
        List<EntityId> units = [.. Enumerable.Range(0, 200).Select(index => sky.Add(index % 2 == 0 ? Hovering : Forward, Place()))];
        foreach (EntityId unit in units) sky.Order([unit], Place());

        (float gap, float lowest, _) = Observe(sky, units);
        Assert.True(gap > 0, $"Two units touched: {gap}");
        Assert.True(lowest >= AirMovement.MinimumClearanceMeters - 0.01f, $"Lowest height {lowest}");

        Vector3 Place()
        {
            while (true)
            {
                var place = new Vector2(700 + random.NextSingle() * (size - 1400), 700 + random.NextSingle() * (size - 1400));
                if (places.Any(other => Vector2.Distance(other, place) < 150)) continue;
                places.Add(place);
                return new Vector3(place.X, 0, place.Y);
            }
        }
    }

    [Fact]
    public void TwoHundredUnitsThroughOnePointOnlyBrushEachOther()
    {
        const float size = 8192;
        var sky = new Sky(size, Hills);
        var units = new List<EntityId>();
        for (int index = 0; index < 200; index++)
        {
            float along = 900 + index / 4 * 128;
            // Every straight way leads through the middle of the map.
            (Vector3 from, Vector3 to) = (index % 4) switch
            {
                0 => (new Vector3(700, 0, along), new Vector3(size - 700, 0, size - along)),
                1 => (new Vector3(size - 700, 0, along), new Vector3(700, 0, size - along)),
                2 => (new Vector3(along, 0, 700), new Vector3(size - along, 0, size - 700)),
                _ => (new Vector3(along, 0, size - 700), new Vector3(size - along, 0, 700))
            };
            EntityId unit = sky.Add(index % 8 < 4 ? Hovering : Forward, from);
            sky.Order([unit], to);
            units.Add(unit);
        }

        (float gap, float lowest, int touches) = Observe(sky, units);
        Assert.True(gap > -2, $"Two units went through each other: {gap}");
        Assert.InRange(touches, 0, 20);
        Assert.True(lowest >= AirMovement.MinimumClearanceMeters - 0.01f, $"Lowest height {lowest}");
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public void LowFuelLeadsHomeInTime(bool hovers)
    {
        AirMovement movement = Kind(hovers);
        var sky = new Sky(8192);
        Vector3 home = new(1000, 0, 1000);
        EntityId unit = sky.Add(movement, home, fuel: 200 * movement.FuelPerSecond);
        sky.Order([unit], new(7300, 0, 7300));

        bool returned = false;
        for (int tick = 0; tick < 200 * TicksPerSecond && !(returned && !sky.Has<MovementOrder>(unit)); tick++)
        {
            sky.Tick();
            if (sky.State(unit).Status != FlightStatus.Returning) continue;
            // An order on the way does not lead to a loss.
            if (!returned) sky.Order([unit], new(7300, 0, 7300));
            returned = true;
        }

        Assert.True(returned);
        Assert.True(sky.Fuel(unit) > 0, "The unit ran out of fuel on its way home.");
        Assert.InRange(Distance(sky.Position(unit), home), 0, movement.BorderMeters);
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public void WithoutFuelItSinksAndStartsAgainWhenFilled(bool hovers)
    {
        AirMovement movement = Kind(hovers);
        var sky = new Sky(4096, Hills);
        EntityId unit = sky.Add(movement, new(2000, 0, 2000), fuel: 5 * movement.FuelPerSecond, home: false);
        sky.Order([unit], new(3000, 0, 3000));
        for (int tick = 0; tick < 40 * TicksPerSecond; tick++) sky.Tick();

        Vector3 down = sky.Position(unit);
        Assert.Equal(FlightStatus.Down, sky.State(unit).Status);
        Assert.False(sky.State(unit).IsAirborne);
        Assert.False(sky.Has<MovementOrder>(unit));
        Assert.Equal(Hills(down.X, down.Z) + movement.Radius, down.Y, 2);

        sky.Fill(unit, 100 * movement.FuelPerSecond);
        for (int tick = 0; tick < 20; tick++) sky.Tick();
        Assert.Equal(down, sky.Position(unit));
        Assert.Equal(100 * movement.FuelPerSecond, sky.Fuel(unit), 6);

        sky.Order([unit], new(2300, 0, 2300));
        float climb = 0;
        for (int tick = 0; tick < 10 * TicksPerSecond; tick++)
        {
            float before = sky.Position(unit).Y;
            sky.Tick();
            climb = MathF.Max(climb, (sky.Position(unit).Y - before) * TicksPerSecond);
        }

        Vector3 up = sky.Position(unit);
        Assert.True(up.Y - Hills(up.X, up.Z) >= AirMovement.MinimumClearanceMeters);
        Assert.True(climb <= movement.ClimbRate + 0.1f, $"Fastest climb {climb}");
    }

    [Theory]
    [MemberData(nameof(BothKinds))]
    public void PatrolAndStopFollowTheCommonRules(bool hovers)
    {
        var sky = new Sky(4096);
        EntityId unit = sky.Add(Kind(hovers), new(1500, 0, 1500));
        Vector3 start = sky.Position(unit), end = new(2300, 0, 1500);
        sky.Submit(new QueuedOrdersCommand(LocalPlayer, [unit], new(QueuedOrderKind.Move, end, EntityId.Invalid,
            FormationTemplate.Compact, sky.Simulation.CurrentTick), QueuedOrderEdit.Replace, true, sky.Simulation.CurrentTick, new()));

        int visits = 0;
        bool towardsEnd = true;
        for (int tick = 0; tick < 150 * TicksPerSecond; tick++)
        {
            sky.Tick();
            if (Distance(sky.Position(unit), towardsEnd ? end : start) > 6) continue;
            visits++;
            towardsEnd = !towardsEnd;
        }

        Assert.True(visits >= 4, $"Visits: {visits}");
        sky.Submit(new StopMovementCommand(LocalPlayer, [unit], sky.Simulation.CurrentTick));
        sky.Tick();
        Vector3 stopped = sky.Position(unit);
        for (int tick = 0; tick < 30 * TicksPerSecond; tick++) sky.Tick();
        Assert.False(sky.Has<QueuedUnitOrders>(unit));
        Assert.Equal(FlightStatus.Holding, sky.State(unit).Status);
        Assert.InRange(Distance(sky.Position(unit), stopped), 0, hovers ? 5 : Forward.TurningRadiusMeters * 3);
    }

    [Fact]
    public void FlightSurvivesSaveAndReplayAndLeavesTheGroundAlone()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 700);
        MatchComposition basis = settings.Composition;
        var flyers = new EntityId[4];
        Vector3 position = default;
        settings = settings with
        {
            Participants = CentralDivideScenario.CreateDefaultParticipants(false, false),
            Composition = basis with
            {
                Key = "air-movement-recovery",
                CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
                {
                    SkirmishStartingBase result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
                    if (start.Player != LocalPlayer) return result;
                    position = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position;
                    for (int index = 0; index < flyers.Length; index++)
                        flyers[index] = factory.Create(content.Units[UnitIds.ScoutVehicle] with { Roles = content.Units[UnitIds.ScoutVehicle].Roles | (index < 2 ? UnitRole.Helicopter : UnitRole.Aircraft), Flight = index < 2 ? Hovering : new AirMovement(100, 55, 15, .6f, 25, 6, 24, 60, 200, .02) },
                            position + new Vector3(index * 30, 0, 60), start.Player);
                    return result;
                }
            }
        };
        using MatchRuntime match = MatchRuntime.Create(settings, TestContext.Current.CancellationToken);
        var simulation = match.Simulation;
        Assert.All(flyers, unit => Assert.False(simulation.Entities.HasComponent<GroundMovement>(unit)));

        simulation.SubmitCommand(new MoveEntitiesCommand(LocalPlayer, flyers, position + new Vector3(500, 0, 300), simulation.CurrentTick),
            simulation.CurrentTick.Next());
        simulation.SubmitCommand(new SetFlightHeightCommand(LocalPlayer, flyers, FlightHeight.High, simulation.CurrentTick),
            simulation.CurrentTick.Next());
        simulation.RunTicks(120, TestContext.Current.CancellationToken);
        Assert.All(flyers, unit =>
        {
            AirMovementState state = simulation.Entities.GetComponent<AirMovementState>(unit);
            Assert.Equal(FlightStatus.Moving, state.Status);
            Assert.Equal(FlightHeight.High, state.Height);
            Assert.False(simulation.Entities.HasComponent<MovementGroupMember>(unit));
        });

        MatchSaveData save = MatchPersistenceService.CaptureSave(match);
        MatchComposition Resolve(string key) => key == settings.Composition.Key ? settings.Composition : throw new InvalidOperationException(key);
        using MatchRuntime restored = MatchPersistenceService.Restore(MatchPersistenceSerializer.DeserializeSave(
            MatchPersistenceSerializer.SerializeSave(save)), Resolve);
        using MatchRuntime playback = MatchPersistenceService.PlayReplay(MatchPersistenceSerializer.DeserializeReplay(
            MatchPersistenceSerializer.SerializeReplay(MatchPersistenceService.CaptureReplay(match))), Resolve);
        Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(playback).ComputeSha256());

        restored.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
        simulation.RunTicks(60, TestContext.Current.CancellationToken);
        Assert.Equal(MatchAuthoritativeSnapshot.Capture(match).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
    }

    [Fact]
    public void EveryBuildingAndHouseStaysBelowTheLowestFlight()
    {
        Assert.All(InitialBuildingDefinitions.CreateCatalog().Definitions,
            building => Assert.True(building.Footprint.Height < AirMovement.MinimumClearanceMeters, building.Key));
        Assert.All(SettlementCatalog.Models,
            // The flight surface rises only for the famous buildings of real places.
            model => Assert.True(model.Height / 1000f < AirMovement.MinimumClearanceMeters || model.Name is "cathedral" or "romanesque_church" or "fair_tower" or "blast_furnace", model.Name));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AirMovement(30, 0, 8, 1, 9, 4, 14, 30, 120, 0));
    }

    [Fact]
    public void OnlyFlyingUnitsHaveAFlightInTheContentIdentity()
    {
        MatchContent content = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation).Composition.Content;
        Assert.All(content.Units.Definitions, unit =>
            Assert.Equal(unit.Flight is not null, System.Text.Json.JsonSerializer.Serialize(unit).Contains("\"Flight\"", StringComparison.Ordinal)));
    }

    private static float Hills(float x, float z) =>
        70 + 45 * MathF.Sin(x / 260) * MathF.Cos(z / 310) + 25 * MathF.Sin((x + z) / 140);

    private static (float Gap, float Lowest, int Touches) Observe(Sky sky, List<EntityId> units)
    {
        float gap = float.PositiveInfinity, lowest = float.PositiveInfinity;
        int ticks = 0, touches = 0;
        var flight = new Stopwatch();
        sky.RunUntilIdle(() =>
        {
            ticks++;
            float now = SmallestGap(sky, units);
            if (now < 0) touches++;
            gap = MathF.Min(gap, now);
            foreach (EntityId unit in units)
                lowest = MathF.Min(lowest, sky.Position(unit).Y - Hills(sky.Position(unit).X, sky.Position(unit).Z));
        }, 400 * TicksPerSecond, flight);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{ticks} ticks, {flight.Elapsed.TotalMilliseconds / ticks:F3} ms each, gap {gap:F2} m, touches {touches}, lowest {lowest:F2} m");
        return (gap, lowest, touches);
    }

    private static float SmallestGap(Sky sky, IReadOnlyList<EntityId> units)
    {
        Span<Vector4> bodies = stackalloc Vector4[units.Count];
        for (int index = 0; index < bodies.Length; index++)
            bodies[index] = new(sky.Position(units[index]), sky.Entities.GetComponent<AirMovement>(units[index]).Radius);
        float smallest = float.PositiveInfinity;
        for (int first = 0; first < bodies.Length; first++)
        for (int second = 0; second < first; second++)
        {
            Vector4 between = bodies[first] - bodies[second];
            // Bodies are wide and flat. Two thirds of the radius above each other is clear.
            float height = MathF.Abs(between.Y) - (bodies[first].W + bodies[second].W) * 0.65f;
            float side = MathF.Sqrt(between.X * between.X + between.Z * between.Z) - bodies[first].W - bodies[second].W;
            smallest = MathF.Min(smallest, MathF.Max(height, side));
        }

        return smallest;
    }

    private static Vector2 Horizontal(Vector3 value) => new(value.X, value.Z);

    private static float Distance(Vector3 left, Vector3 right) => Vector2.Distance(Horizontal(left), Horizontal(right));

    private sealed class Ground(float size, Func<float, float, float>? height) : ITerrainQuery
    {
        public AxisAlignedBounds WorldBounds { get; } = new(Vector3.Zero, new(size, 400, size));

        public bool TrySampleHeight(float worldX, float worldZ, out float result)
        {
            result = height?.Invoke(worldX, worldZ) ?? 0;
            return worldX >= 0 && worldZ >= 0 && worldX <= size && worldZ <= size;
        }

        public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal)
        {
            normal = Vector3.UnitY;
            return true;
        }
    }

    private sealed class Sky
    {
        private readonly InventoryStore _inventories = new();
        private readonly Ground _ground;
        private readonly AirMovementSystem _flight;

        public Sky(float size, Func<float, float, float>? height = null, params AxisAlignedBounds[] buildings)
        {
            _ground = new Ground(size, height);
            _flight = new AirMovementSystem(_ground, _inventories, buildings);
            Simulation.RegisterSystem(new QueuedOrderSystem(new FactionIntelligenceStore(),
                DirectorateContent.CreateWeaponCatalog(), DirectorateContent.CreateArtilleryWeaponCatalog()));
            Simulation.RegisterSystem(new Timed(_flight, this));
        }

        public Stopwatch? Watch { get; private set; }
        public SimulationCoordinator Simulation { get; } = new(ticksPerSecond: TicksPerSecond);
        public ForgeLine.Ecs.EntityRegistry Entities => Simulation.Entities;

        public EntityId Add(AirMovement movement, Vector3 position, double? fuel = null, bool home = true)
        {
            Assert.True(_ground.TrySampleHeight(position.X, position.Z, out float height));
            position.Y = height + movement.LowHeightMeters;
            EntityId unit = Entities.CreateEntity();
            Entities.AddComponent(unit, new WorldTransform(position, Quaternion.Identity, Vector3.One));
            Entities.AddComponent(unit, new ControllableEntity(LocalPlayer, ControllableEntityCategory.Unit));
            Entities.AddComponent(unit, new Combatant(new FactionId(1)));
            Entities.AddComponent(unit, movement);
            Entities.AddComponent(unit, AirMovementState.At(position));
            if (home) Entities.AddComponent(unit, new AirHome(position));
            if (fuel is { } quantity)
                BattlefieldSupplyFactory.AttachUnitSupply(Entities, _inventories, unit, 1000, 10, 0, quantity);
            return unit;
        }

        public void Submit(ISimulationCommand command) => Simulation.SubmitCommand(command, Simulation.CurrentTick.Next());
        public void Order(EntityId[] units, Vector3 target) =>
            Submit(new MoveEntitiesCommand(LocalPlayer, units, target, Simulation.CurrentTick));
        public void Tick() => Simulation.AdvanceOneTick();
        public bool Has<T>(EntityId unit) where T : struct => Entities.HasComponent<T>(unit);
        public Vector3 Position(EntityId unit) => Entities.GetComponent<WorldTransform>(unit).Position;
        public AirMovementState State(EntityId unit) => Entities.GetComponent<AirMovementState>(unit);
        public double Fuel(EntityId unit) =>
            _inventories.GetQuantity(Entities.GetComponent<UnitFuelState>(unit).InventoryId, ResourceIds.Fuel);
        public void Fill(EntityId unit, double quantity) =>
            Assert.True(_inventories.Add(Entities.GetComponent<UnitFuelState>(unit).InventoryId, ResourceIds.Fuel, quantity).Succeeded);

        public void RunUntilIdle(Action? observe = null, int limit = 200 * TicksPerSecond, Stopwatch? watch = null)
        {
            Watch = watch;
            for (int tick = 0; tick < limit; tick++)
            {
                Tick();
                observe?.Invoke();
                if (tick > 5 && Entities.GetComponentCount<MovementOrder>() == 0) return;
            }

            Assert.Fail($"{Entities.GetComponentCount<MovementOrder>()} units did not finish the order.");
        }

        private sealed class Timed(AirMovementSystem inner, Sky sky) : ISimulationSystem
        {
            public SimulationPhase Phase => inner.Phase;

            public void Execute(SimulationContext context)
            {
                sky.Watch?.Start();
                inner.Execute(context);
                sky.Watch?.Stop();
            }
        }
    }
}
