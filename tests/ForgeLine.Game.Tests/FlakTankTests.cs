using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Logistics;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class FlakTankTests(ITestOutputHelper output)
{
    private const int TicksPerSecond = 20;
    private const float DroneSpeed = 26, DroneHealth = 6;
    private static readonly UnitDefinitionCatalog Units = DirectorateContent.CreateUnitCatalog();
    private static readonly WeaponDefinition Guns = DirectorateContent.CreateWeaponCatalog().GetRequired(DirectorateContent.WeaponIds.TwinFlak);

    [Fact]
    public void OneFlakTankStopsSixDronesFromOneDirectionButNotTwelve()
    {
        // The hits depend on the tick, so several starting ticks show that the result is not luck.
        int[] six = [.. Enumerable.Range(0, 40).Select(start => Raid(6, sides: 1, start * 7))];
        int[] twelve = [.. Enumerable.Range(0, 40).Select(start => Raid(12, sides: 1, start * 7))];
        output.WriteLine($"six: {string.Join(' ', six)}{Environment.NewLine}twelve: {string.Join(' ', twelve)}");
        Assert.InRange(six.Count(static arrived => arrived == 0), 37, 40);
        Assert.InRange(twelve.Count(static arrived => arrived > 0), 32, 40);
    }

    [Fact]
    public void AGroupFromTwoSidesKeepsTheGunsTurning()
    {
        int one = Enumerable.Range(0, 12).Sum(start => Raid(8, sides: 1, start * 7));
        int two = Enumerable.Range(0, 12).Sum(start => Raid(8, sides: 2, start * 7));
        output.WriteLine($"one side: {one}  two sides: {two}");
        Assert.True(two > one + 6);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(-135)]
    public void TheGunsTurnAtTheirSpeedBeforeTheyFire(float degrees)
    {
        var battle = new Battle();
        EntityId flak = battle.Add(UnitIds.FlakTank, new(400, 0, 400), 1);
        battle.Tick();
        float angle = degrees * MathF.PI / 180;
        battle.Drone(battle.Position(flak) + new Vector3(MathF.Sin(angle) * 200, 50, MathF.Cos(angle) * 200), Vector3.Zero, health: 1000);
        int ticks = 0;
        while (battle.Count(CombatEventType.ShotFired) == 0)
        {
            battle.Tick();
            Assert.True(++ticks < 100);
        }
        float turn = MathF.Abs(angle) - GunMount.ReadyRadians;
        int expected = Math.Max(1, (int)MathF.Ceiling(turn / Guns.TraverseRadiansPerSecond!.Value * TicksPerSecond));
        Assert.InRange(ticks, expected, expected + 1);
        Assert.InRange(MathF.Abs(MathF.IEEERemainder(angle - battle.Heading(flak), MathF.Tau)), 0, GunMount.ReadyRadians);
    }

    [Fact]
    public void AnAirburstHitsAllEnemiesAroundItAndNobodyElse()
    {
        var battle = new Battle();
        EntityId flak = battle.Add(UnitIds.FlakTank, new(400, 0, 400), 1);
        Vector3 place = new(400, 50, 550);
        EntityId middle = battle.Drone(place, Vector3.Zero, 1000), near = battle.Drone(place + Vector3.UnitX * 5, Vector3.Zero, 1000);
        EntityId far = battle.Drone(place + Vector3.UnitX * 40, Vector3.Zero, 1000), friend = battle.Drone(place - Vector3.UnitX * 5, Vector3.Zero, 1000, side: 1);
        EntityId below = battle.Add(UnitIds.CargoTruck, new(400, 0, 550), 2);
        for (int tick = 0; tick < 200; tick++) battle.Tick();
        double Lost(EntityId unit) => 1000 - battle.Health(unit);
        Assert.True(Lost(middle) > Lost(near) && Lost(near) > 30, $"{Lost(middle)} {Lost(near)}");
        Assert.Equal(0, Lost(far));
        Assert.Equal(0, Lost(friend));
        Assert.Equal(Units[UnitIds.CargoTruck].MaximumHealth, battle.Health(below));
        Assert.Equal(battle.Health(flak), Units[UnitIds.FlakTank].MaximumHealth);
    }

    [Fact]
    public void ItReachesFartherIntoTheAirAndTurnsToWhateverFlies()
    {
        var battle = new Battle();
        EntityId flak = battle.Add(UnitIds.FlakTank, new(400, 0, 400), 1);
        EntityId truck = battle.Add(UnitIds.CargoTruck, new(400, 0, 610), 2);
        battle.Tick();
        Assert.False(battle.Target(flak).IsValid);
        battle.Place(truck, new(400, 1, 590));
        battle.Tick();
        Assert.Equal(truck, battle.Target(flak));
        EntityId drone = battle.Drone(new(400, 50, 740), Vector3.Zero, 1000);
        battle.Tick();
        Assert.Equal(drone, battle.Target(flak));
        battle.Entities.DestroyEntity(drone);
        battle.Tick();
        Assert.Equal(truck, battle.Target(flak));
    }

    [Fact]
    public void AtEqualCostItLosesClearlyToBattleTanks()
    {
        double Worth(UnitId id) => Units[id].Costs.Where(static cost => cost.ResourceId == ResourceIds.Steel || cost.ResourceId == ResourceIds.Electronics).Sum(static cost => cost.Quantity);
        Assert.InRange(Worth(UnitIds.FlakTank) / Worth(UnitIds.MainBattleTank), .6, .7);

        var battle = new Battle();
        EntityId[] flak = [.. Enumerable.Range(0, 3).Select(index => battle.Add(UnitIds.FlakTank, new(300 + index * 12, 0, 300), 1))];
        EntityId[] tanks = [.. Enumerable.Range(0, 2).Select(index => battle.Add(UnitIds.MainBattleTank, new(306 + index * 12, 0, 450), 2, MathF.PI))];
        int ticks = 0;
        while (flak.Any(battle.Entities.IsAlive) && ticks++ < 2000) battle.Tick();
        Assert.DoesNotContain(flak, battle.Entities.IsAlive);
        Assert.All(tanks, tank => Assert.True(battle.Health(tank) > Units[UnitIds.MainBattleTank].MaximumHealth * .7));
    }

    [Fact]
    public void AFullLoadLastsForLessThanAMinuteOfFire()
    {
        var battle = new Battle();
        EntityId flak = battle.Add(UnitIds.FlakTank, new(400, 0, 400), 1);
        battle.Drone(new(400, 50, 550), Vector3.Zero, 1_000_000);
        int last = 0;
        for (int tick = 0; tick < 60 * TicksPerSecond; tick++)
        {
            battle.Tick();
            if (battle.Count(CombatEventType.ShotFired) > 0) last = tick;
        }
        Assert.InRange(last, 15 * TicksPerSecond, 50 * TicksPerSecond);
        Assert.Equal(0, battle.Ammunition(flak), 6);
        Assert.True(battle.Entities.HasComponent<AutomaticResupplyPolicy>(flak));
    }

    [Fact]
    public void ItsRadarFindsTargetsInTheAirButNotOnTheGround()
    {
        var battle = new Battle(knowledge: true);
        EntityId flak = battle.Add(UnitIds.FlakTank, new(60, 0, 60), 1);
        EntityId truck = battle.Add(UnitIds.CargoTruck, new(60, 0, 400), 2);
        EntityId near = battle.Drone(new(60, 50, 440), Vector3.Zero, 1000), far = battle.Drone(new(60, 50, 540), Vector3.Zero, 1000);
        for (int tick = 0; tick < 4; tick++) battle.Tick();
        Assert.True(battle.Knowledge!.IsEntityCurrentlyIdentified(new(1), near));
        Assert.False(battle.Knowledge.IsEntityCurrentlyIdentified(new(1), far));
        Assert.True(battle.Knowledge.IsEntityCurrentlyDetected(new(1), far));
        Assert.False(battle.Knowledge.IsEntityCurrentlyDetected(new(1), truck));
        Assert.True(battle.Entities.IsAlive(flak));
    }

    [Fact]
    public void TheVehicleFactoryBuildsItAfterIndustrialStandardization()
    {
        UnitDefinition unit = Units[UnitIds.FlakTank];
        Assert.Equal(UnitProductionCapability.Vehicle, unit.RequiredProductionCapability);
        TechnologyDefinition research = DirectorateTechnologyDefinitions.CreateCatalog()[TechnologyIds.IndustrialStandardization];
        Assert.Contains(unit.RequiredTechnologyCapability, research.Unlocks);
    }

    // Drones come in ranks of four, 12 m apart, keep that distance and dive on the vehicle. Returns how many arrive.
    private static int Raid(int drones, int sides, int startTick)
    {
        var battle = new Battle();
        EntityId flak = battle.Add(UnitIds.FlakTank, new(400, 0, 400), 1);
        for (int tick = 0; tick < startTick; tick++) battle.Tick();
        Vector3 goal = battle.Position(flak);
        var alive = new List<EntityId>();
        for (int index = 0; index < drones; index++)
        {
            float side = sides == 2 && index % 2 == 1 ? -1 : 1;
            int rank = index / 4, column = index % 4;
            Vector3 start = goal + new Vector3(column * 12 - 18, 50, (370 + rank * 12) * side);
            alive.Add(battle.Drone(start, Vector3.Normalize(goal with { X = start.X } - start) * DroneSpeed, DroneHealth));
        }
        int arrived = 0;
        for (int tick = 0; tick < 30 * TicksPerSecond && alive.Count > 0; tick++)
        {
            battle.Tick();
            for (int index = alive.Count - 1; index >= 0; index--)
            {
                EntityId drone = alive[index];
                if (battle.Entities.IsAlive(drone) && MathF.Abs(battle.Position(drone).Z - goal.Z) > 8) continue;
                if (battle.Entities.IsAlive(drone))
                {
                    arrived++;
                    battle.Entities.DestroyEntity(drone);
                }
                alive.RemoveAt(index);
            }
        }
        Assert.Empty(alive);
        return arrived;
    }

    private sealed class Battle
    {
        private const float Size = 1000;
        private readonly InventoryStore _inventories = new();
        private readonly CombatRuntime _runtime = new();
        private readonly UnitFactory _factory;

        public Battle(bool knowledge = false)
        {
            WeaponCatalog weapons = DirectorateContent.CreateWeaponCatalog();
            ArmorCatalog armor = DirectorateContent.CreateArmorCatalog();
            var ground = new Flat();
            var index = new SpatialGridIndex();
            _factory = new UnitFactory(Entities, _inventories, new CargoTransportSystem(new LogisticsNetwork(), _inventories), ground);
            Simulation.RegisterSystem(new Glider());
            Simulation.RegisterSystem(new SpatialIndexSystem(new SpatialIndexSynchronizer(index)));
            if (knowledge)
            {
                Knowledge = new();
                Simulation.RegisterSystem(new BattlefieldIntelligenceSystem(Knowledge, visualOcclusion: new VisualOcclusionPolicy(ground, TacticalAreaSet.Empty)));
            }
            else Simulation.RegisterSystem(new TargetAcquisitionSystem(weapons, index));
            Simulation.RegisterSystem(new CombatExecutionSystem(weapons, _inventories, _runtime, index, terrain: ground));
            Simulation.RegisterSystem(new CombatDamageResolutionSystem(_runtime, weapons, armor, spatialIndex: index));
            Simulation.RegisterSystem(new CombatEntityLifecycleSystem(_runtime, index));
        }

        public FactionIntelligenceStore? Knowledge { get; }
        public SimulationCoordinator Simulation { get; } = new(ticksPerSecond: TicksPerSecond);
        public EntityRegistry Entities => Simulation.Entities;
        public void Tick() => Simulation.AdvanceOneTick();
        public int Count(CombatEventType type) => _runtime.Events.Count(item => item.Type == type);
        public Vector3 Position(EntityId entity) => Entities.GetComponent<WorldTransform>(entity).Position;
        public double Health(EntityId entity) => Entities.GetComponent<HealthState>(entity).Current;
        public EntityId Target(EntityId entity) => Entities.GetComponent<WeaponState>(entity).Target;
        public float Heading(EntityId entity) => Entities.GetComponent<GunMount>(entity).HeadingRadians;
        public double Ammunition(EntityId entity)
        {
            AmmunitionState state = Entities.GetComponent<AmmunitionState>(entity);
            return _inventories.GetQuantity(state.InventoryId, ResourceIds.Ammunition);
        }

        public void Place(EntityId unit, Vector3 position) =>
            Entities.SetComponent(unit, Entities.GetComponent<WorldTransform>(unit) with { Position = position });

        public EntityId Add(UnitId id, Vector3 position, uint side, float heading = 0)
        {
            EntityId unit = _factory.Create(Units[id] with { InitialAmmunitionFraction = 1 }, position, new PlayerId(side));
            Entities.SetComponent(unit, Entities.GetComponent<WorldTransform>(unit) with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading) });
            return unit;
        }

        public EntityId Drone(Vector3 position, Vector3 velocity, double health, uint side = 2)
        {
            EntityId unit = Entities.CreateEntity();
            Entities.AddComponent(unit, new WorldTransform(position, Quaternion.Identity, Vector3.One));
            Entities.AddComponent(unit, new Combatant(new(side)));
            Entities.AddComponent(unit, new HealthState(health, health));
            Entities.AddComponent(unit, new Targetable(TargetClass.Drone));
            Entities.AddComponent(unit, AirMovementTests.Hovering);
            Entities.AddComponent(unit, AirMovementState.At(position) with { Velocity = velocity });
            Entities.AddComponent(unit, new IntelligenceSignature(new(side), 1));
            Entities.AddComponent(unit, new SpatialPresence(Vector3.One, new SpatialEntryMetadata(side, 0, SpatialMobility.Airborne)));
            return unit;
        }

        // Keeps the speed, so that the tests know where the target is.
        private sealed class Glider : ISimulationSystem
        {
            public SimulationPhase Phase => SimulationPhase.Movement;

            public void Execute(SimulationContext context)
            {
                foreach (EntityId unit in context.Entities.Query<AirMovementState, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
                {
                    WorldTransform transform = context.Entities.GetComponent<WorldTransform>(unit);
                    Vector3 next = transform.Position + context.Entities.GetComponent<AirMovementState>(unit).Velocity / TicksPerSecond;
                    context.Entities.SetComponent(unit, transform with { Position = Vector3.Clamp(next, Vector3.Zero, new(Size, 400, Size)) });
                }
            }
        }

        private sealed class Flat : ITerrainQuery
        {
            public AxisAlignedBounds WorldBounds { get; } = new(Vector3.Zero, new(Size, 400, Size));
            public bool TrySampleHeight(float worldX, float worldZ, out float height) { height = 0; return true; }
            public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal) { normal = Vector3.UnitY; return true; }
        }
    }
}
