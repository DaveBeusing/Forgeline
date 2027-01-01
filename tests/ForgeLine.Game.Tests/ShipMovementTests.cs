using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Logistics;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class ShipMovementTests
{
    private const int TicksPerSecond = 20;
    private static readonly PlayerId LocalPlayer = new(1);

    // They exist only here until the first real ship is built.
    internal static readonly ShipMovement Boat = new(maximumSpeed: 16, acceleration: 2, turnRateRadiansPerSecond: .5f, lengthMeters: 18, beamMeters: 5, draftMeters: 1, heightMeters: 6);
    internal static readonly ShipMovement Freighter = new(maximumSpeed: 9, acceleration: .6f, turnRateRadiansPerSecond: .2f, lengthMeters: 70, beamMeters: 11, draftMeters: 3, heightMeters: 16);

    [Fact]
    public void ShipSpeedsUpSlowlyTurnsInACurveAndStopsAtItsTarget()
    {
        var sea = new Sea(Basin(1200, 1200));
        EntityId boat = sea.Add(Boat, new(300, 0, 300));
        Vector3 target = new(300, 0, 900);
        sea.SetHeading(boat, MathF.PI / 2);
        sea.Order([boat], target);
        float fastest = 0, turn = 0, side = 0;
        sea.RunUntilIdle(() =>
        {
            ShipMovementState before = sea.Before(boat), now = sea.State(boat);
            Assert.True(MathF.Abs(now.Speed - before.Speed) <= Boat.Acceleration * 1.5f / TicksPerSecond + .001f);
            turn = MathF.Max(turn, MathF.Abs(GroundMovementState.NormalizeAngle(now.HeadingRadians - before.HeadingRadians)) * TicksPerSecond);
            fastest = MathF.Max(fastest, now.Speed);
            side = MathF.Max(side, sea.Position(boat).X - 300);
        });
        Assert.InRange(fastest, 15, 16.01f);
        Assert.InRange(turn, .1f, Boat.TurnRateRadiansPerSecond + .001f);
        Assert.InRange(side, 3, 120);
        for (int tick = 0; tick < 200; tick++) sea.Tick();
        Assert.InRange(Distance(sea.Position(boat), target), 0, 12);
        Assert.Equal(0, sea.State(boat).Speed);
        Assert.Equal(ShipStatus.Holding, sea.State(boat).Status);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void TwentyBoatsCrossAHarbourForTwentyMinutes(int seed)
    {
        // A harbour basin with two piers, a narrow mouth and a part of the river in front of it.
        var sea = new Sea(Harbour());
        var random = new Random(seed);
        EntityId[] boats = [.. Enumerable.Range(0, 20).Select(index => sea.Add(Boat, new(80 + index % 5 * 40, 0, 60 + index / 5 * 30)))];
        var trips = new int[boats.Length];
        var resting = new int[boats.Length];
        int longest = 0;
        for (int tick = 0; tick < 20 * 60 * TicksPerSecond; tick++)
        {
            for (int index = 0; index < boats.Length; index++)
            {
                if (sea.Entities.HasComponent<MovementOrder>(boats[index])) { longest = Math.Max(longest, ++resting[index]); continue; }
                if (tick > 0) trips[index]++;
                resting[index] = 0;
                sea.Order([boats[index]], new(random.Next(40, 760), 0, random.Next(0, 2) == 0 ? random.Next(20, 220) : random.Next(400, 580)));
            }
            sea.Tick();
            sea.CheckHulls(boats);
        }
        string report = $"seed {seed}: trips {string.Join(",", trips)}, longest trip {longest / TicksPerSecond} s, {sea.Watch.Elapsed.TotalMilliseconds / (20 * 60 * TicksPerSecond):F3} ms per tick";
        TestContext.Current.TestOutputHelper?.WriteLine(report);
        Assert.True(trips.Min() >= 6 && longest < 240 * TicksPerSecond, report);
    }

    [Fact]
    public void FallenBridgeClosesTheWayAndItsRepairOpensItAgain()
    {
        var sea = new Sea(River(56, bridge: true));
        EntityId boat = sea.Add(Boat, new(400, 0, 100));
        sea.Order([boat], new(400, 0, 1100));
        for (int tick = 0; tick < 5 * TicksPerSecond; tick++) sea.Tick();
        sea.SetBridge(false);
        for (int tick = 0; tick < 120 * TicksPerSecond; tick++) sea.Tick();
        Assert.InRange(sea.Position(boat).Z, 100, 560);
        Assert.Equal(ShipStatus.Blocked, sea.State(boat).Status);
        Assert.Equal(0, sea.State(boat).Speed);
        sea.SetBridge(true);
        sea.RunUntilIdle();
        Assert.InRange(Distance(sea.Position(boat), new(400, 0, 1100)), 0, 12);
    }

    [Fact]
    public void BoatBelowAFallingBridgeStillLeaves()
    {
        var sea = new Sea(River(56, bridge: true));
        EntityId boat = sea.Add(Boat, new(400, 0, 560));
        sea.Order([boat], new(400, 0, 1100));
        while (sea.Position(boat).Z < 600) sea.Tick();
        sea.SetBridge(false);
        sea.RunUntilIdle();
        Assert.InRange(Distance(sea.Position(boat), new(400, 0, 1100)), 0, 12);
    }

    [Fact]
    public void TallShipsStayOnTheirSideOfABridgeAndDeepOnesOutOfShallowWater()
    {
        WaterMap river = Sea.Water(River(120, bridge: true));
        var layer = new WaterLayer(river, Freighter);
        Assert.Equal(300, layer.NearestReachable(new(400, 0, 300), new(400, 0, 200))!.Value.Z);
        Assert.InRange(layer.NearestReachable(new(400, 0, 1100), new(400, 0, 200))!.Value.Z, 480, 569);
        Assert.InRange(new WaterLayer(river, Boat).NearestReachable(new(400, 0, 1100), new(400, 0, 200))!.Value.Z, 1099, 1101);
        Assert.Equal(0, new WaterLayer(river, new(9, .6f, .2f, 70, 11, 6, 16)).SailableCells);
        Assert.Null(new WaterLayer(river, new(9, .6f, .2f, 70, 11, 6, 16)).NearestReachable(new(400, 0, 300), new(400, 0, 200)));
    }

    [Fact]
    public void LongShipTurnsAroundWhereTheWaterIsWideEnough()
    {
        // 48 m of river are too narrow for a ship of 70 m. The basin beside it is not.
        var sea = new Sea(Map(800, 1200, [Area(376, 0, 424, 1200), Area(250, 500, 376, 640)]));
        EntityId ship = sea.Add(Freighter, new(400, 0, 900));
        sea.Order([ship], new(400, 0, 200));
        sea.SetHeading(ship, 0);
        sea.RunUntilIdle(limit: 600 * TicksPerSecond);
        Assert.InRange(Distance(sea.Position(ship), new(400, 0, 200)), 0, 70);
    }

    [Fact]
    public void GroupSailsInALineOnNarrowWaterAndKeepsTheSpeedOfTheSlowest()
    {
        var sea = new Sea(Map(1600, 2400, [Area(200, 0, 1400, 500), Area(760, 500, 808, 1700), Area(200, 1700, 1400, 2400)]));
        ShipMovement slow = new(9, 2, .5f, 18, 5, 1, 6);
        EntityId[] boats = [.. Enumerable.Range(0, 8).Select(index => sea.Add(index == 0 ? slow : Boat, new(600 + index * 40, 0, 200)))];
        sea.Order(boats, new(800, 0, 2100));
        float fastest = 0;
        int inside = 0, abreast = 0;
        sea.RunUntilIdle(() =>
        {
            sea.CheckHulls(boats);
            fastest = MathF.Max(fastest, boats.Max(boat => sea.State(boat).Speed));
            float[] line = [.. boats.Select(boat => sea.Position(boat).Z).Where(z => z is > 700 and < 1500).Order()];
            inside += line.Length;
            abreast += line.Zip(line.Skip(1)).Count(pair => pair.Second - pair.First < Boat.LengthMeters);
        });
        Assert.InRange(fastest, 8.5f, 9.01f);
        Assert.True(abreast <= inside / 20, $"{abreast} of {inside} places side by side");
        Assert.All(boats, boat => Assert.InRange(Distance(sea.Position(boat), new(800, 0, 2100)), 0, 120));
    }

    [Fact]
    public void BoatsThatMeetInANarrowChannelPassEachOther()
    {
        var sea = new Sea(River(56, bridge: true));
        EntityId[] boats = [.. Enumerable.Range(0, 8).Select(index => sea.Add(Boat, new(400, 0, index < 4 ? 60 + index * 50 : 1140 - (index - 4) * 50)))];
        for (int index = 0; index < 8; index++) sea.Order([boats[index]], new(400, 0, index < 4 ? 1140 - index * 50 : 60 + (index - 4) * 50));
        sea.RunUntilIdle(() => sea.CheckHulls(boats));
    }

    [Fact]
    public void ManyBoatsWithOneTargetLieNextToEachOther()
    {
        var sea = new Sea(Basin(1200, 1200));
        EntityId[] boats = [.. Enumerable.Range(0, 12).Select(index => sea.Add(Boat, new(200 + index * 60, 0, 200)))];
        foreach (EntityId boat in boats) sea.Order([boat], new(600, 0, 700));
        sea.RunUntilIdle(() => sea.CheckHulls(boats));
        Assert.All(boats, boat => Assert.InRange(Distance(sea.Position(boat), new(600, 0, 700)), 0, 110));
    }

    [Fact]
    public void QueueAndStopWorkAsOnTheGround()
    {
        var sea = new Sea(Basin(1200, 1200));
        EntityId boat = sea.Add(Boat, new(200, 0, 200));
        sea.Order([boat], new(200, 0, 600));
        sea.Tick();
        sea.Submit(new QueuedOrdersCommand(LocalPlayer, [boat], new(QueuedOrderKind.Move, new(700, 0, 600), EntityId.Invalid,
            FormationTemplate.Compact, sea.Simulation.CurrentTick), QueuedOrderEdit.Append, false, sea.Simulation.CurrentTick, new()));
        sea.RunUntilIdle();
        for (int tick = 0; tick < 90 * TicksPerSecond; tick++) sea.Tick();
        Assert.InRange(Distance(sea.Position(boat), new(700, 0, 600)), 0, 12);
        sea.Order([boat], new(200, 0, 200));
        for (int tick = 0; tick < 100; tick++) sea.Tick();
        sea.Submit(new StopMovementCommand(LocalPlayer, [boat], sea.Simulation.CurrentTick));
        for (int tick = 0; tick < 300; tick++) sea.Tick();
        Assert.Equal(0, sea.State(boat).Speed);
        Assert.False(sea.Entities.HasComponent<ShipRoute>(boat));
    }

    [Fact]
    public void WithoutFuelAShipStopsAndKeepsItsOrder()
    {
        var sea = new Sea(Basin(1200, 1200));
        EntityId boat = sea.Add(Boat, new(200, 0, 200));
        sea.Order([boat], new(200, 0, 1000));
        for (int tick = 0; tick < 200; tick++) sea.Tick();
        sea.Entities.AddComponent(boat, new SupplyMovementConstraint(0, false));
        for (int tick = 0; tick < 300; tick++) sea.Tick();
        Assert.Equal(0, sea.State(boat).Speed);
        Assert.Equal(ShipStatus.OutOfFuel, sea.State(boat).Status);
        sea.Entities.SetComponent(boat, new SupplyMovementConstraint(1, true));
        sea.RunUntilIdle();
        Assert.InRange(Distance(sea.Position(boat), new(200, 0, 1000)), 0, 12);
    }

    [Fact]
    public void SameOrdersGiveTheSameStateAgain()
    {
        static string Run()
        {
            var sea = new Sea(Harbour());
            EntityId[] boats = [.. Enumerable.Range(0, 10).Select(index => sea.Add(Boat, new(80 + index * 40, 0, 60)))];
            for (int round = 0; round < 6; round++)
            {
                foreach (EntityId boat in boats) sea.Order([boat], new((boat.Index * 131 + round * 277) % 700 + 50, 0, round % 2 == 0 ? 480 : 100));
                for (int tick = 0; tick < 20 * TicksPerSecond; tick++) sea.Tick();
            }
            return JsonSerializer.Serialize(sea.Entities.CaptureSnapshot());
        }

        string first = Run();
        Assert.Contains(nameof(ShipRoute), first, StringComparison.Ordinal);
        Assert.Equal(first, Run());
    }

    private static float Distance(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    private static MapWaterArea Area(int left, int top, int right, int bottom, params int[][] holes) =>
        new($"water.{left}.{top}", 100, false, Ring(left, top, right, bottom), holes);

    private static int[] Ring(int left, int top, int right, int bottom) => [left * 10, top * 10, right * 10, top * 10, right * 10, bottom * 10, left * 10, bottom * 10];

    private static BattlefieldDefinition Basin(int width, int height) => Map(width, height, [Area(0, 0, width, height)]);

    private static BattlefieldDefinition Harbour() => Map(800, 600,
        [Area(0, 0, 800, 240, Ring(240, 60, 272, 180), Ring(520, 60, 552, 180)), Area(360, 240, 432, 360), Area(0, 360, 800, 600)]);

    private static BattlefieldDefinition River(int width, bool bridge) => Map(800, 1200, [Area(400 - width / 2, 0, 400 + width / 2, 1200)], bridge ? new(new(360, 0, 580), new(440, 200, 620)) : null);

    private static BattlefieldDefinition Map(int width, int height, MapWaterArea[] waters, AxisAlignedBounds? bridge = null) =>
        new(new("test.water", "Water", width, height, 2), [], [], [], [], [], [],
            bridge is { } bounds ? [new("bridge", "Bridge", bounds.Center, bounds, "edge.bridge", true, true, 100)] : [], [], [],
            CentralDivideBattlefield.Create().TerrainVisual) { Waters = waters };

    private sealed class Sea
    {
        private readonly Dictionary<EntityId, ShipMovementState> _before = [];
        private readonly EntityId _bridge;

        public Sea(BattlefieldDefinition map)
        {
            Simulation.RegisterSystem(new QueuedOrderSystem(new FactionIntelligenceStore(), DirectorateContent.CreateWeaponCatalog(), DirectorateContent.CreateArtilleryWeaponCatalog()));
            Simulation.RegisterSystem(new Timed(new ShipMovementSystem(Water(map)), this));
            if (map.Crossings.Count == 0) return;
            _bridge = Entities.CreateEntity();
            Entities.AddComponent(_bridge, new StrategicInfrastructure("bridge", new LogisticsEdgeId(1), map.Crossings[0].PassageBounds, true, 100));
            Entities.AddComponent(_bridge, StrategicInfrastructureState.Operational);
        }

        public Stopwatch Watch { get; } = new();
        public SimulationCoordinator Simulation { get; } = new(ticksPerSecond: TicksPerSecond);
        public EntityRegistry Entities => Simulation.Entities;

        public static WaterMap Water(BattlefieldDefinition map) => WaterMap.Create(map, new Bed())!;

        public EntityId Add(ShipMovement movement, Vector3 position)
        {
            EntityId unit = Entities.CreateEntity();
            Entities.AddComponent(unit, new WorldTransform(position with { Y = 100 }, Quaternion.Identity, Vector3.One));
            Entities.AddComponent(unit, new ControllableEntity(LocalPlayer, ControllableEntityCategory.Unit));
            Entities.AddComponent(unit, new Combatant(new FactionId(1)));
            Entities.AddComponent(unit, movement);
            Entities.AddComponent(unit, ShipMovementState.At());
            return unit;
        }

        public void SetHeading(EntityId unit, float heading) => Entities.SetComponent(unit, ShipMovementState.At(heading));
        public void SetBridge(bool stands) => Entities.SetComponent(_bridge, stands ? StrategicInfrastructureState.Operational : StrategicInfrastructureState.Disabled);
        public void Submit(ISimulationCommand command) => Simulation.SubmitCommand(command, Simulation.CurrentTick.Next());
        public void Order(EntityId[] units, Vector3 target) => Submit(new MoveEntitiesCommand(LocalPlayer, units, target, Simulation.CurrentTick));
        public Vector3 Position(EntityId unit) => Entities.GetComponent<WorldTransform>(unit).Position;
        public ShipMovementState State(EntityId unit) => Entities.GetComponent<ShipMovementState>(unit);
        public ShipMovementState Before(EntityId unit) => _before[unit];

        public void Tick()
        {
            foreach (EntityId unit in Entities.Query<ShipMovementState>()) _before[unit] = State(unit);
            Simulation.AdvanceOneTick();
        }

        public void CheckHulls(EntityId[] units)
        {
            for (int first = 0; first < units.Length; first++)
                for (int second = 0; second < first; second++)
                {
                    float gap = ShipMovementSystem.Gap(Entities.GetComponent<ShipMovement>(units[first]), Position(units[first]), State(units[first]).HeadingRadians,
                        Entities.GetComponent<ShipMovement>(units[second]), Position(units[second]), State(units[second]).HeadingRadians);
                    Assert.True(gap > 0, $"Two hulls touch at tick {Simulation.CurrentTick.Value}: {Position(units[first])} and {Position(units[second])}.");
                }
        }

        public void RunUntilIdle(Action? observe = null, int limit = 400 * TicksPerSecond)
        {
            for (int tick = 0; tick < limit; tick++)
            {
                Tick();
                observe?.Invoke();
                if (tick > 5 && Entities.GetComponentCount<MovementOrder>() == 0) return;
            }
            var late = new List<string>();
            foreach (EntityId unit in Entities.Query<MovementOrder>()) late.Add($"{Position(unit)} to {Entities.GetComponent<MovementOrder>(unit).WorldTarget}, {State(unit)}");
            Assert.Fail(string.Join("; ", late));
        }

        private sealed class Timed(ShipMovementSystem inner, Sea sea) : ISimulationSystem
        {
            public SimulationPhase Phase => inner.Phase;

            public void Execute(SimulationContext context)
            {
                sea.Watch.Start();
                inner.Execute(context);
                sea.Watch.Stop();
            }
        }

        /// <summary>The bed of every water lies 5 m below its surface.</summary>
        private sealed class Bed : ITerrainQuery
        {
            public AxisAlignedBounds WorldBounds { get; } = new(Vector3.Zero, new(4096, 200, 4096));
            public bool TrySampleHeight(float worldX, float worldZ, out float height) { height = 95; return true; }
            public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal) { normal = Vector3.UnitY; return true; }
        }
    }
}
