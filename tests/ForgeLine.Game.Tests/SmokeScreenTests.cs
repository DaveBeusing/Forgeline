using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class SmokeScreenTests
{
    private static readonly PlayerId Blue = new(1);
    private static readonly PlayerId Red = new(2);

    [Fact]
    public void CloudsGrowShrinkAndEnd()
    {
        var cloud = new SmokeCloud(default, 10, new(100), new(500));
        Assert.Equal(0, cloud.RadiusAt(new(99)));
        Assert.Equal(3.5f, cloud.RadiusAt(new(100)), 3);
        Assert.Equal(10, cloud.RadiusAt(new(140)));
        Assert.Equal(10, cloud.RadiusAt(new(440)));
        Assert.InRange(cloud.RadiusAt(new(499)), 3.5f, 3.7f);
        Assert.Equal(0, cloud.RadiusAt(new(500)));
    }

    [Fact]
    public void SmokeBlocksOnlyLinesThroughItAndNotAtCloseRange()
    {
        var smoke = new SmokeScreenSet();
        Assert.False(smoke.BlocksVisual(default, new(100, 0, 0)));
        Assert.True(smoke.TryAdd(new(50, 40, 8), 10));

        Assert.True(smoke.BlocksVisual(default, new(100, 0, 0)));
        Assert.True(smoke.BlocksVisual(new(100, 0, 0), default));
        Assert.False(smoke.BlocksVisual(new(0, 0, -3), new(100, 0, -3)));
        Assert.False(smoke.BlocksVisual(default, new(39, 0, 0))); // The cloud stands behind the target.
        Assert.True(smoke.BlocksVisual(new(50, 0, 8), new(150, 0, 8))); // From inside.
        Assert.False(smoke.BlocksVisual(new(35, 0, 8), new(35 + TacticalAreaSet.CloseVisualRangeMeters, 0, 8)));

        for (int cloud = 1; cloud < SmokeScreenSet.MaximumClouds; cloud++) Assert.True(smoke.TryAdd(new(0, 0, 500), 1));
        Assert.False(smoke.TryAdd(new(0, 0, 500), 1));
    }

    [Fact]
    public void AVehicleBehindItsSmokeIsLostToEyesButNotToRadar()
    {
        using var field = new Field();
        EntityId observer = field.Unit(Red, new(0, 0, 0));
        EntityId tank = field.Unit(Blue, new(120, 0, 0));
        field.Match.Simulation.Entities.SetComponent(observer, new VisualSensorState(new(2), 250, 1));
        field.Run(3);
        Assert.True(field.Match.Intelligence.IsEntityCurrentlyIdentified(new(2), tank));

        field.Submit(field.Launch(tank));
        field.Run(4);
        Assert.False(field.Match.Intelligence.IsEntityCurrentlyIdentified(new(2), tank));
        // The last known place stays, as with every other contact that is lost.
        Assert.True(field.Match.Intelligence.TryGetContact(new(2), IntelligenceContactKey.FromEntity(tank), out IntelligenceContact contact));
        Assert.False(contact.IsCurrent);
        Assert.InRange(Flat(contact.LastKnownPosition - field.Position(tank)).Length(), 0, 1);

        field.Entities.AddComponent(observer, new RadarSensorState(new(2), 300, 0, 1));
        field.Run(3);
        Assert.True(field.Match.Intelligence.IsEntityCurrentlyDetected(new(2), tank));
        Assert.False(field.Match.Intelligence.IsEntityCurrentlyIdentified(new(2), tank));

        field.Run(SmokeLauncher.DurationTicks);
        Assert.Empty(field.Clouds());
        Assert.True(field.Match.Intelligence.IsEntityCurrentlyIdentified(new(2), tank));
    }

    [Fact]
    public void OneChargeMakesAClosedWallTowardTheEnemy()
    {
        using var field = new Field();
        EntityId enemy = field.Unit(Red, new(120, 0, 30));
        EntityId tank = field.Unit(Blue, default);
        field.Run(3);
        field.Submit(field.Launch(tank));
        field.Run(1);

        SmokeCloud[] clouds = field.Clouds();
        Assert.Equal(SmokeLauncher.CloudsPerCharge, clouds.Length);
        Vector2 toEnemy = Vector2.Normalize(Flat(field.Position(enemy) - field.Position(tank)));
        Vector2 middle = Flat(clouds[1].Center - field.Position(tank));
        Assert.Equal(SmokeLauncher.DistanceMeters, middle.Length(), 2);
        Assert.InRange(Vector2.Dot(Vector2.Normalize(middle), toEnemy), .999f, 1.001f);
        for (int cloud = 1; cloud < clouds.Length; cloud++)
            Assert.InRange(Flat(clouds[cloud].Center - clouds[cloud - 1].Center).Length(), 0, SmokeLauncher.CloudRadiusMeters * 2 - 2);
        Assert.Equal(1, field.Entities.GetComponent<SmokeLauncher>(tank).Charges);
    }

    [Fact]
    public void LaunchersRunOutAndNeighborsShareAWall()
    {
        using var field = new Field();
        EntityId tank = field.Unit(Blue, default);
        EntityId beside = field.Unit(Blue, new(0, 0, 6));
        PlayerTacticalActionCommand together = field.Launch(tank, beside);
        field.Submit(together);
        field.Run(1);
        Assert.Equal(2, together.AcceptedTargetCount);
        Assert.Equal(SmokeLauncher.CloudsPerCharge, field.Clouds().Length);
        Assert.Equal((1, 2), (field.Entities.GetComponent<SmokeLauncher>(tank).Charges, field.Entities.GetComponent<SmokeLauncher>(beside).Charges));

        field.Submit(field.Launch(tank));
        field.Run(1);
        PlayerTacticalActionCommand empty = field.Launch(tank);
        field.Submit(empty);
        field.Run(1);
        Assert.Equal((0, PlayerTacticalActionFailureReason.NoSmoke), (empty.AcceptedTargetCount, empty.FailureReason));
    }

    [Fact]
    public void SupplyRefillsOneChargeAtATimeFromItsAmmunition()
    {
        using var field = new Field();
        EntityId tank = field.Unit(Blue, default);
        field.Entities.SetComponent(tank, new SmokeLauncher(0, 2, default));
        field.Run(SmokeLauncher.RefillTicks * 2);
        Assert.Equal(0, field.Entities.GetComponent<SmokeLauncher>(tank).Charges); // No supply nearby.

        double before = field.Provider(tank, ammunition: 100);
        field.Run(1);
        Assert.Equal(1, field.Entities.GetComponent<SmokeLauncher>(tank).Charges);
        field.Run(SmokeLauncher.RefillTicks - 1);
        Assert.Equal(1, field.Entities.GetComponent<SmokeLauncher>(tank).Charges);
        field.Run(SmokeLauncher.RefillTicks * 2);
        Assert.Equal(2, field.Entities.GetComponent<SmokeLauncher>(tank).Charges);
        Assert.Equal(before - 2 * SmokeLauncher.AmmunitionPerCharge, field.ProviderAmmunition(), 6);
    }

    [Fact]
    public void RetreatWithSmokePutsItTowardTheEnemyAndStillRetreats()
    {
        using var field = new Field();
        EntityId tank = field.Unit(Blue, default);
        Vector3 destination = field.Position(tank) + new Vector3(0, 0, -80);
        field.Submit(PlayerTacticalActionCommand.RetreatWithSmoke(Blue, [tank], destination, field.Match.Simulation.CurrentTick,
            FormationTemplate.Column, field.Match.Intelligence, field.Match.Services.Weapons, field.Match.Services.ArtilleryWeapons));
        field.Run(1);

        Assert.Equal(CombatOrderKind.Retreat, field.Entities.GetComponent<CombatOrderState>(tank).Kind);
        // No enemy is known, so the smoke covers the side the tank leaves.
        Assert.True(field.Clouds()[1].Center.Z > field.Position(tank).Z + 20);
    }

    [Fact]
    public void ASmokeRoundLeavesACloudAndDoesNoDamage()
    {
        using var field = new Field();
        EntityId victim = field.Unit(Red, new(200, 0, 0));
        double health = field.Entities.GetComponent<HealthState>(victim).Current;
        ArtilleryWeaponDefinition gun = field.Match.Services.ArtilleryWeapons.Definitions.Single();
        Vector3 target = field.Position(victim);
        EntityId round = field.Entities.CreateEntity();
        SimulationTick now = field.Match.Simulation.CurrentTick;
        field.Entities.AddComponent(round, new WorldTransform(target, Quaternion.Identity, Vector3.One));
        field.Entities.AddComponent(round, new IndirectFireProjectileState(victim, new(1), gun.Id, target + Vector3.UnitX * 100, target,
            now, new(now.Value + 5), gun.ApexHeightMeters, gun.AreaRadiusMeters, gun.MinimumDamageFraction, gun.Damage)
        { SmokeRadiusMeters = gun.SmokeRadiusMeters });
        field.Run(10);

        SmokeCloud cloud = Assert.Single(field.Clouds());
        Assert.Equal((gun.SmokeRadiusMeters, target), (cloud.RadiusMeters, cloud.Center));
        Assert.Equal(health, field.Entities.GetComponent<HealthState>(victim).Current);
        Assert.False(field.Entities.IsAlive(round));
    }

    [Fact]
    public void ActiveSmokeIsBoundedAndRestoredExactly()
    {
        using var runtime = PracticeScenarioTests.Create(PracticeLessons.ReconKey); // Starts with a scout.
        var gateway = new PlayerCommandGateway(runtime.Simulation, runtime.Services.BuildingCommands,
            runtime.BattlefieldRuntime.MatchStateEntity, 8, intelligence: runtime.Intelligence,
            weapons: runtime.Services.Weapons, artilleryWeapons: runtime.Services.ArtilleryWeapons);
        runtime.Simulation.RegisterTickObserver(gateway);
        EntityId vehicle = runtime.GetBase(Blue).StartingUnits.First(unit => runtime.Simulation.Entities.HasComponent<SmokeLauncher>(unit));
        Assert.True(gateway.SubmitLaunchSmoke(Blue, [vehicle], runtime.Simulation.CurrentTick).Accepted);
        runtime.Simulation.RunTicks(30, TestContext.Current.CancellationToken);
        Assert.Equal(SmokeLauncher.CloudsPerCharge, Clouds(runtime).Length);

        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(
            MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(runtime)));
        using var restored = MatchPersistenceService.Restore(save);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(runtime));
        Assert.Equal(Clouds(runtime), Clouds(restored));
        runtime.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        restored.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        replayed.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        string expected = MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256();
        Assert.Equal(expected, MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        Assert.Equal(expected, MatchAuthoritativeSnapshot.Capture(replayed).ComputeSha256());
        Assert.Throws<MatchPersistenceException>(() => MatchPersistenceService.Restore(save with { SchemaVersion = 15 }));

        using var field = new Field();
        field.Submit(new ManyClouds(SmokeScreenSet.MaximumClouds + 5));
        field.Run(1);
        SmokeCloud[] clouds = field.Clouds();
        Assert.Equal(SmokeScreenSet.MaximumClouds, clouds.Length);
        Assert.DoesNotContain(clouds, cloud => cloud.Center.X < 5); // The ones that would have ended first are gone.
    }

    private static SmokeCloud[] Clouds(MatchRuntime match)
    {
        var clouds = new List<SmokeCloud>();
        foreach (EntityId entity in match.Simulation.Entities.Query<SmokeCloud>(QueryIterationOrder.StableByEntityIndex))
            clouds.Add(match.Simulation.Entities.GetComponent<SmokeCloud>(entity));
        return [.. clouds];
    }

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);

    private sealed class ManyClouds(int count) : ISimulationCommand
    {
        public void Execute(SimulationContext context)
        {
            for (int cloud = 0; cloud < count; cloud++) SmokeSystem.Create(context, new(cloud, 0, 0), 5, 200 + cloud);
        }
    }

    /// <summary>A real match with vehicles on open, level ground.</summary>
    private sealed class Field : IDisposable
    {
        private readonly Vector3 _origin;
        private EntityId _provider;

        public Field() => _origin = FindOpenGround();

        public MatchRuntime Match { get; } = EngagementPolicyTests.Create();
        public EntityRegistry Entities => Match.Simulation.Entities;

        public EntityId Unit(PlayerId owner, Vector3 offset)
        {
            Vector3 position = _origin + offset;
            Assert.True(Match.Terrain.TrySampleHeight(position.X, position.Z, out position.Y));
            EntityId unit = Match.UnitFactory.Create(Match.Services.UnitDefinitions[UnitIds.MainBattleTank], position, owner);
            Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
            return unit;
        }

        public double Provider(EntityId unit, double ammunition)
        {
            Vector3 position = Position(unit) + new Vector3(5, 0, 0);
            _provider = Match.UnitFactory.Create(Match.Services.UnitDefinitions[UnitIds.SupplyTruck], position, Entities.GetComponent<ControllableEntity>(unit).Owner);
            InventoryId inventory = Entities.GetComponent<SupplyProvider>(_provider).InventoryId;
            // The tank's own ammunition is full, so only smoke draws from the provider.
            AmmunitionState own = Entities.GetComponent<AmmunitionState>(unit);
            Match.Inventories.Add(own.InventoryId, ResourceIds.Ammunition,
                own.Capacity - Match.Inventories.GetQuantity(own.InventoryId, ResourceIds.Ammunition));
            double present = Match.Inventories.GetQuantity(inventory, ResourceIds.Ammunition);
            if (present < ammunition) Assert.True(Match.Inventories.Add(inventory, ResourceIds.Ammunition, ammunition - present).Succeeded);
            return ProviderAmmunition();
        }

        public double ProviderAmmunition() => Match.Inventories.GetQuantity(
            Entities.GetComponent<SupplyProvider>(_provider).InventoryId, ResourceIds.Ammunition);

        public PlayerTacticalActionCommand Launch(params EntityId[] units) => PlayerTacticalActionCommand.LaunchSmoke(
            Blue, units, Match.Simulation.CurrentTick, Match.Intelligence, Match.Services.Weapons, Match.Services.ArtilleryWeapons);

        public SmokeCloud[] Clouds() => SmokeScreenTests.Clouds(Match);
        public Vector3 Position(EntityId unit) => Entities.GetComponent<WorldTransform>(unit).Position;
        public void Submit(ISimulationCommand command) => Match.Simulation.SubmitCommand(command, Match.Simulation.CurrentTick.Next());
        public void Run(int ticks) => Match.Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);
        public void Dispose() => Match.Dispose();

        private Vector3 FindOpenGround()
        {
            var sight = new VisualOcclusionPolicy(Match.Terrain, Match.Battlefield.TacticalAreas);
            for (float z = 200; z < 2800; z += 30)
                for (float x = 200; x < 2600; x += 30)
                {
                    bool clear = true;
                    for (int side = -90; side <= 90 && clear; side += 30)
                        for (int along = 0; along <= 210 && clear; along += 30)
                        {
                            var point = new Vector3(x + along, 0, z + side);
                            clear = Match.Terrain.TrySampleHeight(point.X, point.Z, out point.Y) &&
                                Match.Terrain.TrySampleHeight(x, z, out float height) && MathF.Abs(point.Y - height) < 6 &&
                                (along + Math.Abs(side) == 0 || sight.Evaluate(new(x, height, z), point) == VisualTraceResult.Clear);
                        }
                    if (clear) return new(x, 0, z);
                }
            throw new InvalidOperationException("No open level ground.");
        }
    }
}
