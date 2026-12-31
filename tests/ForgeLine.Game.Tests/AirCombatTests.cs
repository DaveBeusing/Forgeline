using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class AirCombatTests
{
    private const int TicksPerSecond = 20;
    private static readonly WeaponId Gun = new(91);

    [Theory]
    [InlineData(TargetClass.Drone)]
    [InlineData(TargetClass.Helicopter)]
    [InlineData(TargetClass.Aircraft)]
    public void OnlyWeaponsMadeForItReachTheAir(TargetClass target)
    {
        Assert.True(WeaponEffectiveness.GeneralPurpose.CanEngage(target));
        Assert.False(new WeaponEffectiveness(TargetClassMask.Ground, 10).CanEngage(target));
        Assert.True(new WeaponEffectiveness(TargetClassMask.Air, 10).CanEngage(target));
        Assert.False(new WeaponEffectiveness(TargetClassMask.Air, 10).CanEngage(TargetClass.Structure));
        // Rifles and machine guns only have a small chance against what is slow.
        WeaponId[] small = target == TargetClass.Aircraft ? [] : [DirectorateContent.WeaponIds.Rifle, DirectorateContent.WeaponIds.MachineGun];
        Assert.Equal(small.Append(DirectorateContent.WeaponIds.TwinFlak).Append(DirectorateContent.WeaponIds.PositionFlak).Append(DirectorateContent.WeaponIds.ShoulderMissile).Append(DirectorateContent.WeaponIds.LauncherMissile)
            .Concat(target == TargetClass.Aircraft ? [] : [DirectorateContent.WeaponIds.NoseGun])
            .Concat(target == TargetClass.Drone ? [] : [DirectorateContent.WeaponIds.FighterMissile]).Append(DirectorateContent.WeaponIds.FighterGun),
            DirectorateContent.CreateWeaponCatalog().Definitions.Where(weapon => weapon.Effectiveness.CanEngage(target)).Select(static weapon => weapon.Id));
        Assert.DoesNotContain(DirectorateContent.CreateArtilleryWeaponCatalog().Definitions, weapon => weapon.Effectiveness.CanEngage(target));
    }

    [Fact]
    public void CrossingIsHarderToHitThanComingCloser()
    {
        var accuracy = new AirAccuracy(.6f, .3f);
        Vector3 away = new(200, 60, 0);
        float still = accuracy.ChanceAt(away, Vector3.Zero), closer = accuracy.ChanceAt(away, Vector3.Normalize(-away) * 60);
        float crossing = accuracy.ChanceAt(away, Vector3.UnitZ * 60), faster = accuracy.ChanceAt(away, Vector3.UnitZ * 120);
        Assert.Equal(.6f, still);
        Assert.Equal(still, closer, 3);
        Assert.True(crossing < still * .6f && faster < crossing);

        // The share of hits over many shots is the chance.
        int hits = Enumerable.Range(0, 4000).Count(tick => accuracy.Hits(new(3, 1), new(9, 1), new((ulong)tick), away, Vector3.UnitZ * 60));
        Assert.InRange(hits / 4000f, crossing - .03f, crossing + .03f);
    }

    [Fact]
    public void AMissCostsTheShotAndDoesNoDamage()
    {
        var battle = new Battle(HitscanGun(new AirAccuracy(.3f, 1)));
        EntityId target = battle.Fly(new(300, 60, 400), Vector3.Zero, health: 100_000);
        EntityId gun = battle.Gun(new(300, 0, 300), target);
        int shots = 0, impacts = 0, hits = 0;
        for (int tick = 0; tick < 1000; tick++)
        {
            battle.Tick();
            shots += battle.Count(CombatEventType.ShotFired);
            impacts += battle.Count(CombatEventType.Impact);
            hits += battle.Count(CombatEventType.DamageApplied);
        }
        Assert.True(shots > 150);
        Assert.Equal(shots, impacts);
        Assert.InRange(hits / (float)shots, .2f, .4f);
        Assert.Equal(100_000 - hits * 10, battle.Entities.GetComponent<HealthState>(target).Current);
        Assert.True(battle.Entities.IsAlive(gun));
    }

    [Fact]
    public void TargetsOnTheGroundAreHitEveryTime()
    {
        var battle = new Battle(HitscanGun(new AirAccuracy(.3f, 1)));
        battle.Gun(new(300, 0, 300), battle.Stand(new(300, 0, 400), new(1), 100_000, 100_000));
        int shots = 0, hits = 0;
        for (int tick = 0; tick < 200; tick++)
        {
            battle.Tick();
            shots += battle.Count(CombatEventType.ShotFired);
            hits += battle.Count(CombatEventType.DamageApplied);
        }
        Assert.True(shots > 30);
        Assert.Equal(shots, hits);
    }

    [Fact]
    public void ShellsAreAimedAheadOfAFlyingTarget()
    {
        var shell = new WeaponDefinition(Gun, 400, 5, 1, new DamagePayload(10), WeaponDeliveryModel.PhysicalProjectile,
            projectileSpeedMetersPerSecond: 200, projectileRadiusMeters: .3f, projectileLifetimeTicks: 60);
        var battle = new Battle(shell);
        // It crosses at 80 m/s, so a shot at the place where it is now would come 80 m too late.
        EntityId target = battle.Fly(new(300, 60, 450), new(80, 0, 0), health: 10_000);
        battle.Gun(new(300, 0, 300), target);
        int hits = 0;
        for (int tick = 0; tick < 50; tick++)
        {
            battle.Tick();
            hits += battle.Count(CombatEventType.DamageApplied);
        }
        Assert.True(hits >= 5, $"{hits} hits");
    }

    [Theory]
    [InlineData(60, 0)]
    [InlineData(-60, 0)]
    [InlineData(0, 60)]
    [InlineData(0, -60)]
    public void ASeekingMissileFollowsATargetThatCrosses(float speedX, float speedZ)
    {
        var battle = new Battle(Seeking);
        EntityId target = battle.Fly(new(400, 60, 550), new(speedX, 0, speedZ), health: 10_000);
        EntityId gun = battle.Gun(new(400, 0, 300), target);
        battle.Entities.AddComponent(gun, default(SeekerLock));
        int hits = 0;
        for (int tick = 0; tick < 5 * TicksPerSecond; tick++)
        {
            battle.Tick();
            hits += battle.Count(CombatEventType.DamageApplied);
        }
        Assert.Equal(1, hits);
    }

    [Fact]
    public void ASeekingMissileWithoutATargetFallsToTheGround()
    {
        var battle = new Battle(Seeking);
        EntityId target = battle.Fly(new(400, 60, 650), Vector3.Zero, health: 10_000), other = battle.Fly(new(400, 60, 690), Vector3.Zero, health: 10_000);
        battle.Entities.AddComponent(battle.Gun(new(400, 0, 300), target), default(SeekerLock));
        while (battle.Entities.GetComponentCount<SeekingMissile>() == 0) battle.Tick();
        battle.Tick();
        battle.Entities.DestroyEntity(target);
        int impacts = 0;
        for (int tick = 0; tick < 5 * TicksPerSecond; tick++)
        {
            battle.Tick();
            impacts += battle.Count(CombatEventType.Impact);
        }
        Assert.Equal(1, impacts);
        Assert.Equal(0, battle.Entities.GetComponentCount<SeekingMissile>());
        Assert.Equal(10_000, battle.Entities.GetComponent<HealthState>(other).Current);
    }

    [Fact]
    public void AWreckFallsInTheDirectionOfFlightAndHitsBothSides()
    {
        var battle = new Battle(HitscanGun(null));
        Vector3 start = new(300, 60, 400), speed = new(40, 0, 0);
        EntityId target = battle.Fly(start, speed, health: 5, fullHealth: 200);
        battle.Gun(new(300, 0, 300), target);
        while (battle.Entities.IsAlive(target)) battle.Tick();
        EntityId wreck = Assert.Single(battle.Wrecks());
        Vector3 where = battle.Position(wreck);
        Assert.True(where.Y > 40);

        // The place where it comes down follows from the place and the speed.
        var twin = new Battle(HitscanGun(null));
        EntityId other = twin.Fly(start, speed, health: 5, fullHealth: 200);
        twin.Gun(new(300, 0, 300), other);
        while (twin.Entities.IsAlive(other) || twin.Entities.GetComponentCount<FallingWreck>() > 0) twin.Tick();
        Vector3 place = twin.Position(Assert.Single(twin.Wrecks()));
        Assert.InRange(place.X, where.X + 60, where.X + 40 * 4);

        EntityId friend = battle.Stand(place, new(1)), enemy = battle.Stand(place + Vector3.UnitZ * 3, new(2)), far = battle.Stand(place + Vector3.UnitX * 40, new(1));
        while (battle.Entities.GetComponentCount<FallingWreck>() > 0) battle.Tick();
        Assert.Equal(place, battle.Position(wreck));
        double Lost(EntityId unit) => 500 - battle.Entities.GetComponent<HealthState>(unit).Current;
        Assert.Equal(100, Lost(friend), 3);
        Assert.InRange(Lost(enemy), 25, 99);
        Assert.Equal(0, Lost(far));
        battle.Tick();
        Assert.Equal(place, battle.Position(wreck));
        Assert.Equal(100, Lost(friend), 3);
    }

    [Theory]
    [InlineData(5, 300, -100, 0)]
    [InlineData(795, 795, 100, 100)]
    [InlineData(400, 3, 0, -100)]
    public void AWreckNeverLeavesTheMap(float x, float z, float speedX, float speedZ)
    {
        var battle = new Battle(HitscanGun(null));
        EntityId target = battle.Fly(new(x, 60, z), new(speedX, 0, speedZ), health: 5);
        battle.Gun(new(Math.Clamp(x, 60, 740), 0, Math.Clamp(z, 60, 740)), target);
        for (int tick = 0; tick < 200; tick++)
        {
            battle.Tick();
            foreach (EntityId wreck in battle.Wrecks())
            {
                Vector3 position = battle.Position(wreck);
                Assert.True(position.X is >= 0 and <= Battle.Size && position.Z is >= 0 and <= Battle.Size, position.ToString());
            }
        }
        Assert.Equal(.5f, battle.Position(Assert.Single(battle.Wrecks())).Y);
    }

    [Theory]
    [InlineData(100, 35)]
    [InlineData(33, 24.5)]
    public void ABadlyDamagedUnitIsSlower(double health, float speed)
    {
        var battle = new Battle(HitscanGun(null), flies: true);
        EntityId unit = battle.Fly(new(100, 45, 100), Vector3.Zero, health, fullHealth: 100);
        battle.Simulation.SubmitCommand(new MoveEntitiesCommand(new PlayerId(1), [unit], new(700, 0, 100), battle.Simulation.CurrentTick),
            battle.Simulation.CurrentTick.Next());
        float fastest = 0;
        for (int tick = 0; tick < 200; tick++)
        {
            battle.Tick();
            Vector3 velocity = battle.Entities.GetComponent<AirMovementState>(unit).Velocity;
            fastest = MathF.Max(fastest, new Vector2(velocity.X, velocity.Z).Length());
        }
        Assert.Equal(speed, fastest, .2f);
    }

    private static WeaponDefinition Seeking => new(Gun, 450, 20, 10, new DamagePayload(110), WeaponDeliveryModel.SeekingMissile, magazineSize: 1, reloadTicks: 160,
        projectileSpeedMetersPerSecond: 180, projectileRadiusMeters: 2, projectileLifetimeTicks: 90, effectiveness: new WeaponEffectiveness(TargetClassMask.Air, 50))
        { Seeker = new MissileSeeker(40, 1.6f, 160) };

    private static WeaponDefinition HitscanGun(AirAccuracy? accuracy) =>
        new(Gun, 400, 5, 1, new DamagePayload(10), WeaponDeliveryModel.Hitscan) { AirAccuracy = accuracy };

    private sealed class Battle
    {
        public const float Size = 800;
        private readonly InventoryStore _inventories = new();
        private readonly CombatRuntime _runtime = new();

        public Battle(WeaponDefinition weapon, bool flies = false)
        {
            var weapons = new WeaponCatalog();
            weapons.Add(weapon);
            var ground = new Flat();
            var index = new SpatialGridIndex();
            Simulation.RegisterSystem(flies ? new AirMovementSystem(ground) : new Glider());
            Simulation.RegisterSystem(new SpatialIndexSystem(new SpatialIndexSynchronizer(index)));
            Simulation.RegisterSystem(new CombatExecutionSystem(weapons, _inventories, _runtime, index, terrain: ground));
            Simulation.RegisterSystem(new FallingWreckSystem(_runtime, ground, index));
            Simulation.RegisterSystem(new CombatDamageResolutionSystem(_runtime, weapons, spatialIndex: index));
            Simulation.RegisterSystem(new CombatEntityLifecycleSystem(_runtime, index));
        }

        public SimulationCoordinator Simulation { get; } = new(ticksPerSecond: TicksPerSecond);
        public ForgeLine.Ecs.EntityRegistry Entities => Simulation.Entities;
        public void Tick() => Simulation.AdvanceOneTick();
        public int Count(CombatEventType type) => _runtime.Events.Count(item => item.Type == type);
        public Vector3 Position(EntityId entity) => Entities.GetComponent<WorldTransform>(entity).Position;

        public List<EntityId> Wrecks()
        {
            var wrecks = new List<EntityId>();
            foreach (EntityId wreck in Entities.Query<UnitWreckPresentationIdentity>(ForgeLine.Ecs.QueryIterationOrder.StableByEntityIndex)) wrecks.Add(wreck);
            return wrecks;
        }

        public EntityId Fly(Vector3 position, Vector3 velocity, double health, double? fullHealth = null)
        {
            EntityId unit = Stand(position, new(1), health, fullHealth ?? health);
            Entities.SetComponent(unit, new SpatialPresence(Vector3.One * 2, new SpatialEntryMetadata(1, 0, SpatialMobility.Airborne)));
            Entities.AddComponent(unit, new Targetable(TargetClass.Helicopter));
            Entities.AddComponent(unit, AirMovementTests.Hovering);
            Entities.AddComponent(unit, AirMovementState.At(position) with { Velocity = velocity });
            Entities.AddComponent(unit, new UnitIdentity(UnitIds.MainBattleTank, new(1)));
            Entities.AddComponent(unit, new VisualIdentity(1));
            Entities.AddComponent(unit, new ControllableEntity(new PlayerId(1), ControllableEntityCategory.Unit));
            return unit;
        }

        public EntityId Stand(Vector3 position, FactionId faction, double health = 500, double fullHealth = 500)
        {
            EntityId unit = Entities.CreateEntity();
            Entities.AddComponent(unit, new WorldTransform(position, Quaternion.Identity, Vector3.One));
            Entities.AddComponent(unit, new Combatant(faction));
            Entities.AddComponent(unit, new HealthState(health, fullHealth));
            Entities.AddComponent(unit, new SpatialPresence(Vector3.One, new SpatialEntryMetadata(faction.Value, 0, SpatialMobility.Mobile)));
            return unit;
        }

        public EntityId Gun(Vector3 position, EntityId target)
        {
            EntityId gun = Stand(position, new(2));
            BattlefieldSupplyFactory.AttachUnitSupply(Entities, _inventories, gun, 10, 5000, 0, initialAmmunition: 5000);
            Entities.AddComponent(gun, new WeaponState(AirCombatTests.Gun, target));
            return gun;
        }

        // Keeps the speed, so that the tests know where the target is.
        private sealed class Glider : ISimulationSystem
        {
            public SimulationPhase Phase => SimulationPhase.Movement;

            public void Execute(SimulationContext context)
            {
                foreach (EntityId unit in context.Entities.Query<AirMovementState, WorldTransform>(ForgeLine.Ecs.QueryIterationOrder.StableByEntityIndex))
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
