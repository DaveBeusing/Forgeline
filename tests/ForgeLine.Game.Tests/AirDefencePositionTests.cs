using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class AirDefencePositionTests
{
    private const int Second = FixedTickClock.DefaultTicksPerSecond;
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly BuildingDefinition Position = DirectorateContent.CreateBuildingCatalog()[BuildingIds.AirDefencePosition];

    [Fact]
    public void ItNeedsFieldEngineeringAndThenStandsInTheBaseOrNextToTroops()
    {
        using var field = new FortificationTests.Field();
        Assert.Equal(BuildingPlacementFailureReason.TechnologyRequired, field.Preview(BuildingIds.AirDefencePosition, field.Center, field.Center)[0].Failure);
        Unlock(field);
        Assert.True(field.Preview(BuildingIds.AirDefencePosition, field.Center, field.Center)[0].IsValid);
        // Without own troops nearby nobody builds it out there.
        field.Entities.DestroyEntity(field.Guard);
        Assert.Equal(BuildingPlacementFailureReason.TroopsRequired, field.Preview(BuildingIds.AirDefencePosition, field.Center, field.Center)[0].Failure);
        // The other field defences do not ask for research.
        Assert.All(DirectorateContent.CreateBuildingCatalog().Definitions.Where(static building => building.Fortification is not (FortificationKind.None or FortificationKind.AirDefencePosition)),
            static building => Assert.False(building.RequiredTechnologyCapability.IsSpecified));
    }

    [Theory]
    [InlineData(300, true, true)]
    [InlineData(340, true, false)]
    [InlineData(140, false, true)]
    [InlineData(200, false, false)]
    public void WithoutPowerItFiresOnlyHalfAsFar(float distance, bool powered, bool fires)
    {
        using var field = new FortificationTests.Field();
        EntityId position = Build(field, field.Center);
        Power(field, position, powered);
        EntityId drone = Hover(field, field.Position(position) + Vector3.Normalize(new Vector3(0, .25f, 1)) * distance);
        field.Run(4 * Second);
        Assert.Equal(!powered, RadarOperation.AimsBySight(field.Entities, position));
        Assert.Equal(fires, field.Entities.GetComponent<HealthState>(drone).Current < 10_000);
    }

    [Fact]
    public void ItNeedsAmmunitionFromTheNetwork()
    {
        using var field = new FortificationTests.Field();
        EntityId position = Build(field, field.Center);
        InventoryId ammunition = field.Entities.GetComponent<AmmunitionState>(position).InventoryId;
        Assert.Equal(Position.InitialAmmunition, field.Match.Inventories.GetQuantity(ammunition, ResourceIds.Ammunition));
        EntityId drone = Hover(field, field.Position(position) + new Vector3(0, 50, 100));
        field.Run(25 * Second);
        Assert.InRange(field.Match.Inventories.GetQuantity(ammunition, ResourceIds.Ammunition), 0, .49);
        Assert.Equal(BattlefieldSupplyStatus.Unsupplied, field.Entities.GetComponent<UnitSupplyState>(position).Status);
        double health = field.Entities.GetComponent<HealthState>(drone).Current;
        field.Run(2 * Second);
        Assert.Equal(health, field.Entities.GetComponent<HealthState>(drone).Current);

        EntityId truck = field.Unit(UnitIds.SupplyTruck, field.Position(position) + new Vector3(16, 0, 0), Blue);
        InventoryId cargo = field.Entities.GetComponent<SupplyProvider>(truck).InventoryId;
        field.Match.Inventories.Add(cargo, ResourceIds.Ammunition, 100);
        field.Run(4 * Second);
        Assert.True(field.Entities.GetComponent<HealthState>(drone).Current < health);
    }

    [Fact]
    public void ThreePositionsAroundABaseStopEightAttackDrones()
    {
        using var field = new FortificationTests.Field();
        Unlock(field);
        EntityId depot = field.Unit(UnitIds.CargoTruck, field.Center, Blue);
        field.Entities.SetComponent(depot, new HealthState(500, 500));
        foreach (Vector3 place in new[] { new Vector3(0, 0, 40), new Vector3(-32, 0, -20), new Vector3(32, 0, -20) })
        {
            // The troops that allow the building come along. They hold their fire and do not help with the defence.
            field.Entities.SetComponent(field.Guard, field.Entities.GetComponent<WorldTransform>(field.Guard) with { Position = field.Ground(field.Center + place + new Vector3(0, 0, -20)) });
            field.Run(1);
            Power(field, Build(field, field.Center + place), true);
        }
        EntityId[] teams = [.. Enumerable.Range(0, 4).Select(index => field.Unit(UnitIds.DroneTeam, field.Center + new Vector3(index * 12 - 18, 0, 560), Red))];
        foreach (EntityId team in teams) field.Entities.SetComponent(team, field.Entities.GetComponent<StrikeLauncher>(team) with { Stock = 2 });
        EntityId eyes = field.Entities.CreateEntity();
        field.Entities.AddComponent(eyes, new WorldTransform(field.Center + new Vector3(0, 60, 0), Quaternion.Identity, Vector3.One));
        field.Entities.AddComponent(eyes, new VisualSensorState(new FactionId((uint)Red.Value), 200));
        field.Run(2);
        Assert.True(field.Match.Intelligence.IsEntityCurrentlyIdentified(new FactionId((uint)Red.Value), depot));
        field.Submit(new AttackCommand(Red, teams, depot, field.Match.Simulation.CurrentTick));

        var seen = new HashSet<EntityId>();
        for (int tick = 0; tick < 60 * Second; tick++)
        {
            field.Run(1);
            foreach (EntityId drone in field.Entities.Query<StrikeDrone>()) seen.Add(drone);
        }
        Assert.Equal(8, seen.Count);
        Assert.Equal(500, field.Entities.GetComponent<HealthState>(depot).Current);
        Assert.Equal(3, Positions(field).Count(position => field.Entities.GetComponent<HealthState>(position).Fraction == 1));
    }

    [Fact]
    public void ABattleTankDestroysItAndAScoutDoesNot()
    {
        using var field = new FortificationTests.Field();
        EntityId position = Build(field, field.Center);
        Assert.True(BattlefieldContactIdentity.IsGunPosition(field.Entities.GetComponent<IntelligenceSignature>(position).IdentityKey));
        Assert.False(BattlefieldContactIdentity.IsScenery(field.Entities.GetComponent<IntelligenceSignature>(position).IdentityKey));
        EntityId scout = field.Unit(UnitIds.ScoutVehicle, field.VisibleFrom(position, 90), Red);
        field.Run(20 * Second);
        Assert.False(field.Entities.IsAlive(scout) && !field.Entities.GetComponent<HealthState>(scout).IsDepleted);
        Assert.True(field.Entities.IsAlive(position));

        // Nobody gives an order here: a gun that is identified is a target like a vehicle.
        field.Unit(UnitIds.MainBattleTank, field.VisibleFrom(position, 120), Red);
        field.Run(40 * Second);
        Assert.False(field.Entities.IsAlive(position));
    }

    [Fact]
    public void ArtilleryTakesItAsATargetOnceItIsIdentified()
    {
        using var field = new FortificationTests.Field();
        EntityId position = Build(field, field.Center);
        EntityId gun = field.Unit(UnitIds.MobileArtillery, field.Center + new Vector3(0, 0, 500), Red);
        var red = new FactionId((uint)Red.Value);
        Assert.DoesNotContain(field.Match.Intelligence.CaptureContacts(red), contact => contact.IdentityKey == BattlefieldContactIdentity.AirDefencePosition);
        EntityId eyes = field.Entities.CreateEntity();
        field.Entities.AddComponent(eyes, new WorldTransform(field.Position(position) + new Vector3(20, 10, 0), Quaternion.Identity, Vector3.One));
        field.Entities.AddComponent(eyes, new VisualSensorState(red, 100));
        field.Run(3);
        IntelligenceContact found = Assert.Single(field.Match.Intelligence.CaptureContacts(red), contact => contact.IdentityKey == BattlefieldContactIdentity.AirDefencePosition);
        // Transport helicopters do not land in the fire of a position that their side knows.
        EntityId lift = field.Unit(UnitIds.TransportHelicopter, field.Center + new Vector3(0, 0, 400), Red);
        Assert.True(Assert.Single(field.Match.Services.AirLift.Preview(field.Entities, [lift], LiftTask.Land, field.Center)).IsDangerous);
        var mission = new FireMissionCommand(Red, [gun], found.ContactKey, requestedRounds: 6, field.Match.Simulation.CurrentTick);
        field.Submit(mission);
        field.Run(60 * Second);
        Assert.Equal(1, mission.AcceptedTargetCount);
        Assert.True(!field.Entities.IsAlive(position) || field.Entities.GetComponent<HealthState>(position).Fraction < 1);
    }

    [Fact]
    public void VehiclesDriveAroundIt()
    {
        using var field = new FortificationTests.Field();
        Assert.True(field.IsOpen(field.Center));
        EntityId position = Build(field, field.Center);
        Vector3 place = field.Position(position);
        Assert.False(field.IsOpen(place));
        EntityId truck = field.Unit(UnitIds.SupplyTruck, place + new Vector3(0, 0, -36), Blue);
        Vector3 goal = field.Ground(place + new Vector3(0, 0, 36));
        field.Submit(new MoveEntitiesCommand(Blue, [truck], goal, field.Match.Simulation.CurrentTick));
        float closest = float.MaxValue;
        for (int tick = 0; tick < 25 * Second; tick++)
        {
            field.Run(1);
            closest = MathF.Min(closest, Vector2.Distance(Flat(field.Position(truck)), Flat(place)));
        }
        Assert.InRange(Vector2.Distance(Flat(field.Position(truck)), Flat(goal)), 0, 8);
        Assert.True(closest > 4, $"{closest}");
    }

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);

    private static EntityId Build(FortificationTests.Field field, Vector3 place)
    {
        Unlock(field);
        InventoryId stock = field.Entities.GetComponent<InventoryStorage>(field.Match.GetBase(Blue).CommandCore).InventoryId;
        foreach (BuildingResourceCost cost in Position.Costs) field.Match.Inventories.Add(stock, cost.ResourceId, cost.Quantity);
        return field.Build(BuildingIds.AirDefencePosition, place);
    }

    private static List<EntityId> Positions(FortificationTests.Field field)
    {
        var positions = new List<EntityId>();
        foreach (EntityId entity in field.Entities.Query<CompletedBuilding>())
            if (field.Entities.GetComponent<CompletedBuilding>(entity).BuildingId == BuildingIds.AirDefencePosition) positions.Add(entity);
        return positions;
    }

    private static void Unlock(FortificationTests.Field field)
    {
        if (TechnologyStateQueries.IsCapabilityUnlocked(field.Entities, Blue, TechnologyCapabilityIds.FieldEngineering)) return;
        field.Entities.AddComponent(field.Entities.CreateEntity(), new TechnologyCapabilityUnlock(Blue, TechnologyCapabilityIds.FieldEngineering,
            TechnologyIds.IndustrialStandardization, field.Match.Simulation.CurrentTick));
    }

    private static void Power(FortificationTests.Field field, EntityId position, bool on)
    {
        PowerConsumer consumer = field.Entities.GetComponent<PowerConsumer>(position);
        field.Entities.SetComponent(position, new PowerConsumer(consumer.Demand, consumer.Priority, on, on ? consumer.AllocatedPower : 0, consumer.State));
        field.Run(1);
        if (!on) return;
        EntityId plant = field.Entities.CreateEntity();
        field.Entities.AddComponent(plant, new PowerGenerator(50));
        field.Entities.AddComponent(plant, field.Entities.GetComponent<PowerNetworkMembership>(position));
        field.Run(2);
        Assert.True(RadarOperation.IsOperational(field.Entities, position));
    }

    /// <summary>A drone that stays in place and takes many hits.</summary>
    private static EntityId Hover(FortificationTests.Field field, Vector3 place)
    {
        EntityId unit = field.Entities.CreateEntity();
        field.Entities.AddComponent(unit, new WorldTransform(place, Quaternion.Identity, Vector3.One));
        field.Entities.AddComponent(unit, new Combatant(new((uint)Red.Value)));
        field.Entities.AddComponent(unit, new HealthState(10_000, 10_000));
        field.Entities.AddComponent(unit, new Targetable(TargetClass.Drone));
        field.Entities.AddComponent(unit, AirMovementTests.Hovering);
        field.Entities.AddComponent(unit, AirMovementState.At(place));
        field.Entities.AddComponent(unit, new IntelligenceSignature(new((uint)Red.Value), 1));
        field.Entities.AddComponent(unit, new SpatialPresence(Vector3.One, new SpatialEntryMetadata((uint)Red.Value, 0, SpatialMobility.Airborne)));
        return unit;
    }
}
