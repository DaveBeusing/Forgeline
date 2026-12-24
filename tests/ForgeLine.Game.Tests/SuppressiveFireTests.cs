using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class SuppressiveFireTests
{
    private static readonly PlayerId Blue = new(1);
    private static readonly PlayerId Red = new(2);

    [Fact]
    public void FireAtAnAreaPinsASquadWithoutDamageAndItRecovers()
    {
        var field = new Field();
        EntityId shooter = field.Add(UnitIds.RifleSquad, Blue, new(0, 0, 0));
        EntityId squad = field.Add(UnitIds.RifleSquad, Red, new(80, 0, 0));

        field.Suppress([shooter], new(80, 0, 0));
        int pinnedAt = field.RunUntil(() => field.Level(squad) == SuppressionLevel.Pinned, 1200);

        Assert.InRange(pinnedAt, 100, 600); // 5 to 30 seconds for one squad
        Assert.Equal(field.Entities.GetComponent<HealthState>(squad).Maximum, field.Entities.GetComponent<HealthState>(squad).Current);
        Assert.Equal(CombatOrderStatus.Engaging, field.Entities.GetComponent<TacticalCombatState>(shooter).Status);

        field.Submit(new StopCombatCommand(Blue, [shooter], field.Simulation.CurrentTick));
        // The existing decay needs (1 - 0.35) / 0.12 seconds at most.
        Assert.InRange(field.RunUntil(() => field.Level(squad) == SuppressionLevel.Normal, 200), 1, 120);
        Assert.False(field.Entities.HasComponent<AreaFire>(shooter));
    }

    [Fact]
    public void FireStopsWhenTheAmmunitionRunsOut()
    {
        var field = new Field();
        EntityId shooter = field.Add(UnitIds.RifleSquad, Blue, new(0, 0, 0), ammunition: 5);

        field.Suppress([shooter], new(80, 0, 0));
        field.Run(200);

        Assert.Equal(5UL, field.Runtime.Metrics.TotalShotsFired);
        Assert.Equal(5, field.Runtime.Metrics.TotalAmmunitionConsumed);
        Assert.Equal(CombatOrderKind.HoldPosition, field.Entities.GetComponent<CombatOrderState>(shooter).Kind);
        Assert.False(field.Entities.HasComponent<AreaFire>(shooter));
    }

    [Fact]
    public void OnlyUnitsWithASuitableWeaponAcceptTheOrder()
    {
        var field = new Field();
        EntityId squad = field.Add(UnitIds.RifleSquad, Blue, new(0, 0, 0));
        EntityId tank = field.Add(UnitIds.MainBattleTank, Blue, new(0, 0, 20));
        EntityId enemy = field.Add(UnitIds.RifleSquad, Red, new(0, 0, 40));
        SuppressAreaCommand mixed = field.Suppress([squad, tank, enemy], new(80, 0, 0));
        SuppressAreaCommand unsuitable = field.Suppress([tank], new(80, 0, 0));
        field.Run(2);

        Assert.Equal((1, 2, false), (mixed.AcceptedTargetCount, mixed.RejectedTargetCount, mixed.LacksSuitableWeapon));
        Assert.Equal((0, 1, true), (unsuitable.AcceptedTargetCount, unsuitable.RejectedTargetCount, unsuitable.LacksSuitableWeapon));
        Assert.False(field.Entities.HasComponent<CombatOrderState>(tank));
    }

    [Fact]
    public void HoldFireAndAnotherOrderEndTheFire()
    {
        var field = new Field();
        EntityId shooter = field.Add(UnitIds.RifleSquad, Blue, new(0, 0, 0));
        field.Suppress([shooter], new(80, 0, 0));
        field.Run(20);
        ulong shots = field.Runtime.Metrics.TotalShotsFired;
        Assert.NotEqual(0UL, shots);

        field.Entities.SetComponent(shooter, new FirePolicyState(FirePolicy.HoldFire));
        field.Run(60);
        Assert.Equal(shots, field.Runtime.Metrics.TotalShotsFired);

        field.Entities.SetComponent(shooter, FirePolicyState.FireAtWill);
        field.Run(60);
        shots = field.Runtime.Metrics.TotalShotsFired;
        field.Submit(new MoveEntitiesCommand(Blue, [shooter], new(0, 0, 50), field.Simulation.CurrentTick));
        field.Run(60);
        Assert.InRange(field.Runtime.Metrics.TotalShotsFired, shots, shots + 1);
        Assert.False(field.Entities.HasComponent<AreaFire>(shooter));
    }

    [Fact]
    public void AUnitOutOfRangeDrivesCloserFirst()
    {
        var field = new Field();
        EntityId shooter = field.Add(UnitIds.RifleSquad, Blue, new(0, 0, 0));
        field.Suppress([shooter], new(300, 0, 0));
        field.Run(5);

        Assert.Equal(CombatOrderStatus.Pursuing, field.Entities.GetComponent<TacticalCombatState>(shooter).Status);
        Assert.Equal(new Vector3(300, 0, 0), field.Entities.GetComponent<MovementOrder>(shooter).WorldTarget);
        Assert.Equal(0UL, field.Runtime.Metrics.TotalShotsFired);

        WorldTransform pose = field.Entities.GetComponent<WorldTransform>(shooter);
        field.Entities.SetComponent(shooter, pose with { Position = new(220, 1, 0) });
        field.Run(5);
        Assert.False(field.Entities.HasComponent<MovementOrder>(shooter));
        Assert.NotEqual(0UL, field.Runtime.Metrics.TotalShotsFired);
    }

    [Fact]
    public void HitsAlsoSuppressTheNeighborsButNeverTheOwnSide()
    {
        var field = new Field();
        EntityId shooter = field.Add(UnitIds.RifleSquad, Blue, new(0, 0, 0));
        EntityId target = field.Add(UnitIds.RifleSquad, Red, new(80, 0, 0));
        EntityId beside = field.Add(UnitIds.RifleSquad, Red, new(80, 0, 4));
        EntityId alongTheShot = field.Add(UnitIds.RifleSquad, Red, new(70, 0, 0));
        EntityId behind = field.Add(UnitIds.RifleSquad, Red, new(89, 0, 0));
        EntityId friend = field.Add(UnitIds.RifleSquad, Blue, new(80, 0, -3));
        EntityId tank = field.Add(UnitIds.MainBattleTank, Red, new(80, 0, 4));
        field.Aim(shooter, target);
        field.Run(1);

        double shot = field.Weapon(shooter).Suppression!.PerShot;
        Assert.Equal(8.0 / 95 * 3, field.Value(target), 6); // The stronger effect of a hit is its damage.
        Assert.Equal(shot / 2, field.Value(beside), 6);
        Assert.Equal(shot, field.Value(alongTheShot), 6);
        Assert.Equal(0, field.Value(behind));
        Assert.Equal(0, field.Value(friend));
        Assert.False(field.Entities.HasComponent<SuppressionState>(tank));
    }

    [Fact]
    public void AnAbsorbedHitStillSuppresses()
    {
        var field = new Field();
        EntityId shooter = field.Add(UnitIds.RifleSquad, Blue, new(0, 0, 0));
        EntityId target = field.Add(UnitIds.RifleSquad, Red, new(80, 0, 0));
        double maximum = field.Entities.GetComponent<HealthState>(target).Maximum;
        field.Entities.SetComponent(target, HealthState.Full(maximum * 1000));
        field.Aim(shooter, target);
        field.Run(1);

        Assert.Equal(field.Weapon(shooter).Suppression!.PerShot, field.Value(target), 6);
    }

    [Fact]
    public void CoverLowersSuppressionOnceForHitsAndForNearFire()
    {
        TacticalAreaDefinition cover = new("cover.test", "COVER", new(new(70, -10, -20), new(100, 10, 20)), .65, false);
        var open = new Field();
        var covered = new Field(cover);
        foreach (Field field in new[] { open, covered })
        {
            EntityId shooter = field.Add(UnitIds.RifleSquad, Blue, new(0, 0, 0));
            field.Aim(shooter, field.Add(UnitIds.RifleSquad, Red, new(80, 0, 0)));
            field.Add(UnitIds.RifleSquad, Red, new(80, 0, 3));
            field.Run(1);
        }

        EntityId[] units = [.. open.Units.Skip(1)];
        Assert.Equal(2, units.Length);
        Assert.All(units, unit => Assert.Equal(open.Value(unit) * .65, covered.Value(unit), 6));
    }

    [Fact]
    public void WorkPerTickIsLimited()
    {
        var field = new Field();
        EntityId squad = field.Add(UnitIds.RifleSquad, Red, new(80, 0, 0));
        EntityId shooter = field.Add(UnitIds.RifleSquad, Blue, new(0, 0, 0));
        field.Run(1);
        var weapon = new WeaponSuppression(.001, 6);
        field.Weapons.Add(new WeaponDefinition(new(901), 100, 1, 1, new DamagePayload(1), WeaponDeliveryModel.Hitscan, suppression: weapon));
        for (int shot = 0; shot < SuppressiveFire.MaximumImpactsPerTick + 50; shot++)
            field.Runtime.QueueGroundImpact(shooter, new(901), new(80, 0, 0), Vector3.UnitX);
        field.Run(1);

        Assert.Equal(SuppressiveFire.MaximumImpactsPerTick * weapon.PerShot, field.Value(squad), 6);
    }

    [Fact]
    public void ImpactsSpreadEvenlyInsideTheArea()
    {
        Vector3[] points = [.. Enumerable.Range(0, 2000).Select(tick =>
            SuppressiveFire.ImpactPoint(new(50, 3, 50), new EntityId(7, 1), new((ulong)tick)) - new Vector3(50, 3, 50))];

        Assert.All(points, point => Assert.InRange(point.Length(), 0, SuppressiveFire.AreaRadiusMeters));
        Assert.InRange(points.Aggregate(Vector3.Zero, (sum, point) => sum + point).Length() / points.Length, 0, 1);
        // A quarter of the area lies within half the radius.
        Assert.InRange(points.Count(point => point.Length() < SuppressiveFire.AreaRadiusMeters / 2), 400, 600);
    }

    [Fact]
    public void OrderSurvivesSaveAndReplay()
    {
        using var runtime = EngagementPolicyTests.Create();
        var gateway = new PlayerCommandGateway(runtime.Simulation, runtime.Services.BuildingCommands,
            runtime.BattlefieldRuntime.MatchStateEntity, 8, intelligence: runtime.Intelligence,
            weapons: runtime.Services.Weapons, artilleryWeapons: runtime.Services.ArtilleryWeapons);
        runtime.Simulation.RegisterTickObserver(gateway);
        EntityId engineer = runtime.GetBase(Blue).StartingUnits.First(unit => runtime.Simulation.Entities.HasComponent<WeaponState>(unit));
        Vector3 center = runtime.Simulation.Entities.GetComponent<WorldTransform>(engineer).Position + new Vector3(200, 0, 0); // Out of range, so the unit drives closer.
        Assert.True(runtime.Terrain.TrySampleHeight(center.X, center.Z, out center.Y));
        Assert.True(gateway.SubmitSuppressArea(Blue, [engineer], center, runtime.Simulation.CurrentTick).Accepted);
        runtime.Simulation.RunTicks(30, TestContext.Current.CancellationToken);
        Assert.True(gateway.Results.TryRead(out var result));
        Assert.Equal(1, result.AcceptedTargets);
        Assert.Equal(CombatOrderStatus.Pursuing, runtime.Simulation.Entities.GetComponent<TacticalCombatState>(engineer).Status);

        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(
            MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(runtime)));
        using var restored = MatchPersistenceService.Restore(save);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(runtime));
        CombatOrderState order = restored.Simulation.Entities.GetComponent<CombatOrderState>(engineer);
        Assert.Equal((CombatOrderKind.SuppressArea, center), (order.Kind, order.Destination));
        runtime.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        restored.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        replayed.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        string expected = MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256();
        Assert.Equal(expected, MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        Assert.Equal(expected, MatchAuthoritativeSnapshot.Capture(replayed).ComputeSha256());

        Assert.Throws<MatchPersistenceException>(() => MatchPersistenceService.Restore(save with { SchemaVersion = 13 }));
    }

    private sealed class Field
    {
        private readonly InventoryStore _inventories = new();
        private readonly UnitDefinitionCatalog _definitions = DirectorateContent.CreateUnitCatalog();

        public Field(params TacticalAreaDefinition[] areas)
        {
            Weapons = DirectorateContent.CreateWeaponCatalog();
            var index = new SpatialGridIndex(new SpatialGridSettings());
            Simulation.RegisterSystem(new SuppressionSystem());
            Simulation.RegisterSystem(new TacticalOrderPreparationSystem());
            Simulation.RegisterSystem(new SpatialIndexSystem(new SpatialIndexSynchronizer(index)));
            Simulation.RegisterSystem(new TacticalCombatSystem(Weapons, new FactionIntelligenceStore()));
            Simulation.RegisterSystem(new CombatExecutionSystem(Weapons, _inventories, Runtime, index));
            Simulation.RegisterSystem(new CombatDamageResolutionSystem(Runtime, Weapons, DirectorateContent.CreateArmorCatalog(),
                cover: new CoverMap(new TacticalAreaSet(areas)), spatialIndex: index));
        }

        public SimulationCoordinator Simulation { get; } = new(ticksPerSecond: 20);
        public ForgeLine.Ecs.EntityRegistry Entities => Simulation.Entities;
        public CombatRuntime Runtime { get; } = new();
        public WeaponCatalog Weapons { get; }
        public List<EntityId> Units { get; } = [];

        public EntityId Add(UnitId id, PlayerId owner, Vector3 position, double ammunition = 1000)
        {
            UnitDefinition definition = _definitions[id];
            EntityId entity = Entities.CreateEntity();
            Entities.AddComponent(entity, new WorldTransform(position + Vector3.UnitY, Quaternion.Identity, definition.VisualScale));
            Entities.AddComponent(entity, new ControllableEntity(owner, ControllableEntityCategory.Unit));
            Entities.AddComponent(entity, new Combatant(new FactionId((uint)owner.Value)));
            Entities.AddComponent(entity, new Targetable(id == UnitIds.MainBattleTank ? TargetClass.ArmoredVehicle : TargetClass.Infantry));
            Entities.AddComponent(entity, HealthState.Full(definition.MaximumHealth));
            Entities.AddComponent(entity, new WeaponState(definition.WeaponId, EntityId.Invalid));
            Entities.AddComponent(entity, FirePolicyState.FireAtWill);
            Entities.AddComponent(entity, definition.Movement);
            Entities.AddComponent(entity, GroundMovementState.Stationary(0));
            Entities.AddComponent(entity, new NavigationAgent(definition.MovementClass));
            Entities.AddComponent(entity, new SpatialPresence(definition.VisualScale * .5f,
                new SpatialEntryMetadata(owner.Value, (ulong)ControllableEntityCategory.Unit, SpatialMobility.Mobile)));
            if (id == UnitIds.RifleSquad)
            {
                Entities.AddComponent(entity, SuppressionProfile.InfantryDefault);
                Entities.AddComponent(entity, SuppressionState.Clear);
            }
            InventoryId inventory = _inventories.CreateInventory(new InventorySpecification(ammunition, [ResourceIds.Ammunition]));
            Assert.True(_inventories.Add(inventory, ResourceIds.Ammunition, ammunition).Succeeded);
            Entities.AddComponent(entity, new AmmunitionState(inventory, ammunition));
            Units.Add(entity);
            return entity;
        }

        public void Aim(EntityId shooter, EntityId target) =>
            Entities.SetComponent(shooter, Entities.GetComponent<WeaponState>(shooter) with { Target = target });

        public SuppressAreaCommand Suppress(EntityId[] units, Vector3 center)
        {
            var command = new SuppressAreaCommand(Blue, units, center, Simulation.CurrentTick, Weapons);
            Submit(command);
            return command;
        }

        public void Submit(ISimulationCommand command) => Simulation.SubmitCommand(command, Simulation.CurrentTick.Next());

        public void Run(int ticks) => Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);

        public int RunUntil(Func<bool> done, int limit)
        {
            for (int tick = 1; tick <= limit; tick++)
            {
                Run(1);
                if (done()) return tick;
            }
            Assert.Fail("The expected state was not reached.");
            return 0;
        }

        public WeaponDefinition Weapon(EntityId unit) => Weapons.GetRequired(Entities.GetComponent<WeaponState>(unit).WeaponId);
        public double Value(EntityId unit) => Entities.GetComponent<SuppressionState>(unit).Value;
        public SuppressionLevel Level(EntityId unit) => Entities.GetComponent<SuppressionState>(unit).Level;
    }
}
