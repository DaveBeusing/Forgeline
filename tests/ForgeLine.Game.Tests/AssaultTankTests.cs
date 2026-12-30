using System.Numerics;
using System.Text;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class AssaultTankTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly MatchContent Content = CentralDivideScenario.CreateContent();
    private static readonly UnitDefinition Heavy = Content.Units[UnitIds.AssaultTank], Tank = Content.Units[UnitIds.MainBattleTank];

    [Fact]
    public void ItsFrontWithstandsFarMoreShellsThanItsRear()
    {
        WeaponDefinition shell = Content.Weapons.GetRequired(Tank.WeaponId);
        ArmorProfileDefinition armour = Content.Armor.GetRequired(Heavy.ArmorProfileId);
        double Left(ArmorZone zone, int hits) => Heavy.MaximumHealth - hits * ArmorDamageResolver.Resolve(shell.Damage, shell.Effectiveness, armour, zone).AppliedDamage;
        Assert.True(Left(ArmorZone.Front, 4) > Heavy.MaximumHealth * .75);
        Assert.True(Left(ArmorZone.Rear, 2) > 0);
        Assert.True(Left(ArmorZone.Rear, 10) <= 0 && Left(ArmorZone.Front, 10) > 0);
        Assert.Equal(2.6, UnitDuels.Cost(Heavy) / UnitDuels.Cost(Tank), 2);
        Assert.Equal(TechnologyCapabilityIds.HeavyArmour, Heavy.RequiredTechnologyCapability);
        Assert.Contains(TechnologyIds.MechanizedSystems, Content.Technologies[TechnologyIds.HeavyArmour].Prerequisites);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissilesFromTheSidesDestroyItAtALowerPrice(bool carriers)
    {
        const int seeds = 12;
        UnitId kind = UnitIds.AntiTankTeam;
        Assert.True(3 * UnitDuels.Cost(Content.Units[kind]) < UnitDuels.Cost(Heavy));
        // A recon team sees the tank for the two carriers. It stays out of the reach of the second gun.
        Assert.True(2 * UnitDuels.Cost(Content.Units[UnitIds.MissileCarrier]) + UnitDuels.Cost(Content.Units[UnitIds.ReconTeam]) < UnitDuels.Cost(Heavy));
        UnitDuels.Arena arena = UnitDuels.Arena.Find(ScenarioRegistry.Default.Resolve(SettledBattlefields.SplitBasinKey));
        var won = new (double Heavy, double Others)[seeds];
        Parallel.For(0, seeds, seed =>
        {
            if (carriers) { won[seed] = MissileCarrierTests.Ambush(arena, seed, Heavy.Id, scouts: 200); return; }
            using var field = new LightTankTests.Field(seed);
            EntityId heavy = field.Unit(Heavy.Id, default, Red, new(0, 1));
            EntityId[] others = [field.Unit(kind, new(170, 10), Blue, new(-1, 0)), field.Unit(kind, new(-170, 10), Blue, new(1, 0)), field.Unit(kind, new(170, -20), Blue, new(-1, 0))];
            field.Run(2400, () => field.Left(heavy) == 0 || others.All(unit => field.Left(unit) == 0));
            won[seed] = (field.Left(heavy), others.Count(unit => field.Left(unit) > 0));
        });
        string report = string.Join(' ', won.Select(static item => $"{item.Heavy:0.00}/{item.Others:0.0}"));
        TestContext.Current.TestOutputHelper?.WriteLine(report);
        Assert.True(won.Count(static item => item.Heavy == 0) >= seeds * .8, report);
    }

    [Fact]
    public void ItOpensALaneThroughMinesWireAndAWallForWhoeverFollows()
    {
        using var field = new FortificationTests.Field();
        EntityId mines = field.Build(BuildingIds.Minefield, field.Center + new Vector3(0, 0, -32)), wire = field.Build(BuildingIds.BarbedWire, field.Center + new Vector3(0, 0, -16));
        EntityId wall = field.Build(BuildingIds.BarrierWall, field.Center), beside = field.Build(BuildingIds.BarrierWall, field.Center + new Vector3(16, 0, 0));
        EntityId heavy = field.Unit(Heavy.Id, field.Center + new Vector3(0, 0, -66), Red);
        field.Entities.SetComponent(heavy, new FirePolicyState(FirePolicy.HoldFire));
        double health = Health(heavy);
        Move([heavy], field.Center + new Vector3(0, 0, -11));
        field.Run(400);
        Assert.False(field.Entities.IsAlive(mines));
        Assert.False(field.Entities.IsAlive(wire));
        Assert.Equal(health, Health(heavy));

        Assert.True(ObstacleClearing.CanOpen(field.Entities, heavy, wall, Red));
        field.Submit(new MoveEntitiesCommand(Red, [heavy], field.Center, field.Match.Simulation.CurrentTick, shape: new() { Clear = wall }));
        for (int tick = 0; tick < 600 && Stands(wall); tick++) field.Run(1);
        Assert.False(Stands(wall));
        field.Run(100);
        Assert.True(Stands(beside));
        Assert.False(field.Entities.HasComponent<ClearObstacleOrder>(heavy));
        Assert.True(field.CanCross(0, NavigationMovementClass.Heavy));

        EntityId truck = field.Unit(UnitIds.CargoTruck, field.Center + new Vector3(0, 0, -62), Red);
        health = Health(truck);
        Move([heavy], field.Center + new Vector3(30, 0, 60));
        Move([truck], field.Center + new Vector3(0, 0, 50));
        field.Run(500);
        Assert.InRange(Vector3.Distance(field.Position(truck), field.Center + new Vector3(0, 0, 50)), 0, 15);
        Assert.Equal(health, Health(truck));

        double Health(EntityId unit) => field.Entities.GetComponent<HealthState>(unit).Current;
        bool Stands(EntityId entity) => field.Entities.IsAlive(entity) && !(field.Entities.TryGetComponent(entity, out HealthState state) && state.IsDepleted);
        void Move(EntityId[] units, Vector3 place) => field.Submit(new MoveEntitiesCommand(Red, units, field.Ground(place), field.Match.Simulation.CurrentTick));
    }

    [Fact]
    public void TheRollersClearMinesOnOrderButABunkerIsTooMuchForThem()
    {
        using var field = new FortificationTests.Field();
        EntityId mines = field.Build(BuildingIds.Minefield, field.Center), next = field.Build(BuildingIds.Minefield, field.Center + new Vector3(16, 0, 0)), bunker = field.Build(BuildingIds.Bunker, field.Center + new Vector3(-32, 0, 0));
        EntityId heavy = field.Unit(Heavy.Id, field.Center + new Vector3(0, 0, -30), Red);
        field.Entities.SetComponent(heavy, new FirePolicyState(FirePolicy.HoldFire));
        Assert.False(ObstacleClearing.CanOpen(field.Entities, heavy, mines, Red));
        field.Entities.SetComponent(mines, field.Entities.GetComponent<Minefield>(mines).FoundBy(Red));
        Assert.True(ObstacleClearing.CanOpen(field.Entities, heavy, mines, Red));
        Assert.False(ObstacleClearing.CanOpen(field.Entities, heavy, bunker, Red));
        field.Submit(new MoveEntitiesCommand(Red, [heavy], field.Center, field.Match.Simulation.CurrentTick, shape: new() { Clear = mines }));
        field.Run(400);
        Assert.False(field.Entities.IsAlive(mines));
        Assert.True(field.Entities.IsAlive(next));
        Assert.False(field.Entities.HasComponent<ClearObstacleOrder>(heavy));
    }

    [Fact]
    public void TheSecondGunFiresAtInfantryWhileTheMainGunFiresAtATank()
    {
        using var field = new LightTankTests.Field(0);
        EntityId heavy = field.Unit(Heavy.Id, default, Blue, new(0, 1));
        EntityId tank = field.Harmless(UnitIds.MainBattleTank, new(120, 0), 1e6), squad = field.Harmless(UnitIds.RifleSquad, new(-100, 0));
        field.Entities.SetComponent(heavy, new FirePolicyState(FirePolicy.HoldFire));
        field.Run(100);
        Assert.Equal(1, field.Left(squad));
        Assert.False(field.Entities.GetComponent<SecondGun>(heavy).Target.IsValid);

        field.Entities.SetComponent(heavy, new FirePolicyState(FirePolicy.FireAtWill));
        field.Run(400, () => field.Left(squad) < 1 && field.Left(tank) < 1);
        Assert.True(field.Left(squad) < 1 && field.Left(tank) < 1);
        Assert.Equal(squad, field.Entities.GetComponent<SecondGun>(heavy).Target);
        Assert.Equal(tank, field.Entities.GetComponent<WeaponState>(heavy).Target);
    }

    [Fact]
    public void ItsShellsHurtWhoeverStandsNextToTheTarget()
    {
        using var field = new LightTankTests.Field(0);
        EntityId heavy = field.Unit(Heavy.Id, default, Blue, new(1, 0));
        EntityId tank = field.Harmless(UnitIds.MainBattleTank, new(200, 0), 1e6);
        EntityId near = field.Harmless(UnitIds.RifleSquad, new(200, 5)), far = field.Harmless(UnitIds.RifleSquad, new(200, 40));
        field.Run(400, () => field.Left(tank) < 1);
        field.Run(2);
        Assert.True(field.Left(near) < .9, $"{field.Left(near)}");
        Assert.Equal(1, field.Left(far));
        Assert.True(field.Left(heavy) == 1);
    }

    [Fact]
    public void ARepairTakesTwiceAsLongAndTwiceTheMaterial()
    {
        (double heavyHealth, double heavySteel) = Repair(Heavy.Id);
        (double health, double steel) = Repair(Tank.Id);
        Assert.Equal(health / 2, heavyHealth, 6);
        Assert.Equal(steel, heavySteel, 6);

        static (double Health, double Steel) Repair(UnitId kind)
        {
            var simulation = new SimulationCoordinator();
            var inventories = new InventoryStore();
            EntityRegistry entities = simulation.Entities;
            InventoryId stock = inventories.CreateInventory(new InventorySpecification(1000, [ResourceIds.Steel]));
            inventories.Add(stock, ResourceIds.Steel, 500);
            EntityId depot = entities.CreateEntity();
            entities.AddComponent(depot, WorldTransform.Identity);
            entities.AddComponent(depot, HealthState.Full(100));
            entities.AddComponent(depot, new RepairProvider(stock, Blue, 40, 4, ResourceIds.Steel, .25));
            EntityId unit = new UnitFactory(entities, inventories, new CargoTransportSystem(new(), inventories)).Create(Content.Units[kind], new(5, 0, 0), Blue);
            HealthState full = entities.GetComponent<HealthState>(unit);
            entities.SetComponent(unit, new HealthState(full.Maximum - 300, full.Maximum));
            simulation.RegisterSystem(new RepairRecoverySystem(inventories));
            simulation.RunTicks(20, TestContext.Current.CancellationToken);
            return (entities.GetComponent<HealthState>(unit).Current - full.Maximum + 300, 500 - inventories.GetQuantity(stock, ResourceIds.Steel));
        }
    }

    [Fact]
    public void OnlyAWeakBridgeStopsItAndTheWayLeadsAround()
    {
        MatchComposition composition = ScenarioRegistry.Default.Resolve(SplitBasinBattlefield.CompositionKey);
        BattlefieldDefinition map = composition.Battlefield;
        TerrainWorld terrain = composition.CreateTerrain(map);
        // Every existing map carries heavy vehicles everywhere, and says nothing about it.
        Assert.Empty(map.WeakCrossings);
        byte[] artifact = BattlefieldMapArtifact.Capture(map).Serialize();
        Assert.DoesNotContain("isWeak", Encoding.UTF8.GetString(artifact), StringComparison.OrdinalIgnoreCase);

        BattlefieldCrossingDefinition bridge = map.GetCrossing("crossing.basin_bridge");
        AxisAlignedBounds[] weak = [bridge.PassageBounds];
        HierarchicalPathfinder strong = Build([]), soft = Build(weak);
        (float Meters, bool OverBridge) usual = Way(strong, NavigationMovementClass.Heavy), around = Way(soft, NavigationMovementClass.Heavy);
        Assert.True(usual.OverBridge);
        Assert.False(around.OverBridge);
        Assert.True(around.Meters > usual.Meters + 200);
        foreach (NavigationMovementClass other in (NavigationMovementClass[])[NavigationMovementClass.Infantry, NavigationMovementClass.Wheeled, NavigationMovementClass.Tracked])
            Assert.Equal(Way(strong, other), Way(soft, other));

        // The entry survives the file of the map.
        BattlefieldCrossingDefinition copy = System.Text.Json.JsonSerializer.Deserialize<BattlefieldCrossingDefinition>(System.Text.Json.JsonSerializer.Serialize(new BattlefieldCrossingDefinition { Key = "k", IsWeak = true }));
        Assert.True(copy.IsWeak);

        HierarchicalPathfinder Build(AxisAlignedBounds[] bridges) => new(NavigationWorld.Build(terrain, map.CreateNavigationObstacles(),
            new NavigationGridSettings { CellSizeMeters = 16, StaticObstacleClearanceMeters = .5f }, new NavigationSectorSettings { SectorSizeCells = 8 }, weakBridges: bridges));
        (float, bool) Way(HierarchicalPathfinder finder, NavigationMovementClass movement)
        {
            NavigationPath path = finder.FindPath(map.Starts[0].Position, map.Starts[1].Position, NavigationCapabilities.For(movement)).Path!;
            AxisAlignedBounds span = bridge.PassageBounds;
            return (path.Diagnostics.RouteLengthMeters, path.Waypoints.Prepend(map.Starts[0].Position).Zip(path.Waypoints).Any(leg => Enumerable.Range(0, 101).Select(step => Vector3.Lerp(leg.First, leg.Second, step * .01f))
                .Any(place => place.X >= span.Minimum.X && place.X <= span.Maximum.X && place.Z >= span.Minimum.Z && place.Z <= span.Maximum.Z)));
        }
    }
}
