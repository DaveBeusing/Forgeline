using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class PatrolVehicleTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly MatchContent Content = CentralDivideScenario.CreateContent();
    private static readonly UnitDefinition Patrol = Content.Units[UnitIds.PatrolVehicle], Scout = Content.Units[UnitIds.ScoutVehicle];

    [Fact]
    public void ItIsTheCheapestAndFastestVehicleAndNeedsNoResearch()
    {
        Assert.False(Patrol.RequiredTechnologyCapability.IsSpecified);
        Assert.InRange(Patrol.Costs.Sum(static cost => cost.Quantity) / Scout.Costs.Sum(static cost => cost.Quantity), .65, .75);
        Assert.All(Content.Units.Definitions, unit => Assert.True(unit.Id == Patrol.Id || unit.Flight is not null || unit.Movement.MaximumSpeed < Patrol.Movement.MaximumSpeed, unit.Key));
        // Only this vehicle is open.
        Assert.Equal([Patrol.Id], Content.Units.Definitions.Where(static unit => unit.PassengerFire > 0).Select(static unit => unit.Id));
        Assert.Throws<InvalidOperationException>(() => (Patrol with { PassengerFire = 1.5f }).Validate());
        Assert.Throws<InvalidOperationException>(() => (Patrol with { PassengerCapacity = 0 }).Validate());
    }

    [Fact]
    public void ATankDestroysItWithOneHitAndItSurvivesTheSplintersThatKillASmallTeam()
    {
        double Loss(WeaponId weapon, UnitDefinition unit, ArmorZone zone)
        {
            ArmorProfileDefinition profile = Content.Armor.GetRequired(unit.ArmorProfileId);
            if (Content.Artillery.TryGet(weapon, out ArtilleryWeaponDefinition? shell) && shell is not null) return ArmorDamageResolver.Resolve(shell.Damage, shell.Effectiveness, profile, zone).AppliedDamage;
            WeaponDefinition gun = Content.Weapons.GetRequired(weapon);
            return ArmorDamageResolver.Resolve(gun.Damage, gun.Effectiveness, profile, zone).AppliedDamage;
        }
        Assert.All(Enum.GetValues<ArmorZone>(), zone => Assert.True(Loss(DirectorateContent.WeaponIds.MainBattleCannon, Patrol, zone) >= Patrol.MaximumHealth));
        double splinters = Loss(DirectorateContent.WeaponIds.Mortar, Patrol, ArmorZone.Top);
        Assert.True(splinters * 2 < Patrol.MaximumHealth);
        Assert.True(splinters >= Content.Units[UnitIds.MarksmanTeam].MaximumHealth);
    }

    [Fact]
    public void RifleFireDestroysIt()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId vehicle = town.Unit(UnitIds.PatrolVehicle, Red, new(-60, 0, 60));
        town.Entities.SetComponent(vehicle, new FirePolicyState(FirePolicy.HoldFire));
        town.Unit(UnitIds.RifleSquad, Blue, new(-60, 0, 0));
        Until(town, 700, () => !town.Entities.IsAlive(vehicle) || town.Health(vehicle) <= 0);
    }

    [Fact]
    public void ASquadInsideFiresHalfAsFastAndFollowsTheFirePolicyOfTheVehicle()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        (EntityId vehicle, EntityId squad) = Loaded(town, UnitIds.RifleSquad);
        EntityId target = town.Unit(UnitIds.CargoTruck, Red, new(-60, 0, 130));
        town.Entities.SetComponent(target, new HealthState(90000, 90000));
        town.Entities.SetComponent(vehicle, new FirePolicyState(FirePolicy.HoldFire));
        town.Run(60);
        Assert.False(town.Entities.GetComponent<WeaponState>(squad).Target.IsValid);

        town.Entities.SetComponent(vehicle, FirePolicyState.FireAtWill);
        int inside = Shots(town, squad, 400);
        Assert.Equal(target, town.Entities.GetComponent<WeaponState>(squad).Target);
        // Everything else stays as in a closed vehicle.
        Assert.False(town.Match.Services.SpatialIndex.Contains(squad));
        Assert.False(town.Entities.HasComponent<Targetable>(squad) || town.Entities.HasComponent<GroundMovement>(squad));

        town.Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [vehicle], town.Position(vehicle), town.Match.Simulation.CurrentTick, shape: new() { Transport = TransportOrder.Unload }), town.Match.Simulation.CurrentTick.Next());
        Until(town, 200, () => !town.Entities.HasComponent<Passenger>(squad));
        town.Run(20);
        int outside = Shots(town, squad, 400);
        Assert.InRange(inside / (double)outside, .45, .55);
    }

    [Fact]
    public void CrewsAndSquadsInAClosedVehicleDoNotFire()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        (_, EntityId crew) = Loaded(town, UnitIds.MachineGunTeam);
        Assert.False(town.Entities.HasComponent<WeaponState>(crew) || town.Entities.HasComponent<AutoTargetState>(crew));
        (_, EntityId squad) = Loaded(town, UnitIds.RifleSquad, UnitIds.InfantryFightingVehicle, 50);
        Assert.False(town.Entities.HasComponent<WeaponState>(squad) || town.Entities.HasComponent<AutoTargetState>(squad));
    }

    [Fact]
    public void WhoeverOnlyReturnsFireAnswersTheVehicle()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        (EntityId vehicle, EntityId squad) = Loaded(town, UnitIds.RifleSquad);
        town.Entities.RemoveComponent<WeaponState>(vehicle);
        EntityId enemy = town.Unit(UnitIds.RifleSquad, Red, new(-60, 0, 130));
        town.Entities.SetComponent(enemy, new FirePolicyState(FirePolicy.ReturnFire));
        Until(town, 200, () => town.Entities.GetComponent<FirePolicyState>(enemy).RetaliationTarget.IsValid);
        Assert.Equal(vehicle, town.Entities.GetComponent<FirePolicyState>(enemy).RetaliationTarget);
        double health = town.Health(squad);
        Until(town, 200, () => town.Health(vehicle) < Patrol.MaximumHealth);
        Assert.Equal(health, town.Health(squad));
    }

    [Fact]
    public void ItCatchesAScoutThatFleesOnARoad()
    {
        using MatchRuntime match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 694, composition: ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey)) with
            { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
        EntityRegistry entities = match.Simulation.Entities;
        SettlementStreet street = match.Battlefield.Settlement.Streets.MaxBy(static street => Vector2.Distance(street.Start, street.End));
        (Vector3 Start, Vector3 End) road = (Ground(street.Start), Ground(street.End));
        Vector3 way = Vector3.Normalize(road.End - road.Start);
        EntityId scout = Unit(UnitIds.ScoutVehicle, Red, road.Start + way * 80), patrol = Unit(UnitIds.PatrolVehicle, Blue, road.Start + way * 20);
        float gap = Gap();
        match.Simulation.SubmitCommand(new MoveEntitiesCommand(Red, [scout], road.End, match.Simulation.CurrentTick), match.Simulation.CurrentTick.Next());
        match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [patrol], road.End, match.Simulation.CurrentTick), match.Simulation.CurrentTick.Next());
        match.Simulation.RunTicks(300, TestContext.Current.CancellationToken);
        Assert.True(Gap() < gap - 25, $"{gap} {Gap()} {road.Start} {road.End}");

        Vector3 Ground(Vector2 place) => new(place.X, match.Terrain.TrySampleHeight(place.X, place.Y, out float height) ? height : 0, place.Y);
        float Gap() => Vector3.Distance(entities.GetComponent<WorldTransform>(scout).Position, entities.GetComponent<WorldTransform>(patrol).Position);
        EntityId Unit(UnitId kind, PlayerId owner, Vector3 place)
        {
            EntityId unit = match.UnitFactory.Create(match.Services.UnitDefinitions[kind], place, owner);
            entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
            return unit;
        }
    }

    [Fact]
    public void FourVehiclesUnloadTheirSquadsUnderFire()
    {
        int runs = int.TryParse(Environment.GetEnvironmentVariable("FORGELINE_TRANSPORT_RUNS"), out int wanted) ? wanted : 4;
        for (int run = 0; run < runs; run++)
        {
            using var town = new SolidObstacleTests.Town("shed_wood", 0);
            var random = new Random(694 + run);
            float Spread() => random.NextSingle() * 8 - 4;
            EntityId[] vehicles = [.. Enumerable.Range(0, 4).Select(i => town.Unit(UnitIds.PatrolVehicle, Blue, new(-80 + i * 14 + Spread(), 0, 0 + Spread())))];
            EntityId[] squads = [.. Enumerable.Range(0, 4).Select(i => town.Unit(UnitIds.RifleSquad, Blue, new(-80 + i * 14 + Spread(), 0, -22 + Spread())))];
            EntityId[] all = [.. vehicles, .. squads];
            Order(town, all, default, new() { Transport = TransportOrder.Board });
            Until(town, 500, () => squads.All(town.Entities.HasComponent<Passenger>));
            EntityId gun = town.Unit(UnitIds.InfantryFightingVehicle, Red, new(-60 + Spread(), 0, 230));
            foreach (EntityId unit in all) town.Entities.SetComponent(unit, new HealthState(4000, 4000));
            town.Entities.SetComponent(gun, new HealthState(90000, 90000));
            Order(town, vehicles, new(-60 + Spread(), 0, 90 + Spread()), new() { Transport = TransportOrder.Unload });
            Until(town, 900, () => !squads.Any(town.Entities.HasComponent<Passenger>) && !vehicles.Any(town.Entities.HasComponent<UnloadOrder>));
            Assert.Contains(all, unit => town.Health(unit) < 4000);
            town.Entities.DestroyEntity(gun);
            Vector3[] left = [.. all.Select(town.Position)];
            Order(town, all, new(-60, 0, 10), null);
            town.Run(260);
            for (int i = 0; i < all.Length; i++) Assert.True(Vector3.Distance(town.Position(all[i]), left[i]) > 5, $"run {run}: unit {i} is stuck");
        }
    }

    [Fact]
    public void PassengersThatFireSurviveSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7694);
        MatchComposition basis = settings.Composition;
        EntityId vehicle = default, squad = default, enemy = default;
        MatchComposition composition = basis with { Key = "patrol-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 30);
            vehicle = factory.Create(content.Units[UnitIds.PatrolVehicle], place, Blue);
            squad = factory.Create(content.Units[UnitIds.RifleSquad], place + new Vector3(0, 0, -12), Blue);
            enemy = factory.Create(content.Units[UnitIds.CargoTruck], place + new Vector3(0, 0, 70), Red);
            entities.SetComponent(enemy, new HealthState(9000, 9000));
            return result;
        } };
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        var gateway = new PlayerCommandGateway(original.Simulation, original.Services.BuildingCommands, original.BattlefieldRuntime.MatchStateEntity, 8,
            intelligence: original.Intelligence, weapons: original.Services.Weapons, artilleryWeapons: original.Services.ArtilleryWeapons);
        original.Simulation.RegisterTickObserver(gateway);
        EntityRegistry entities = original.Simulation.Entities;
        Assert.True(gateway.SubmitMovement(Blue, [squad, vehicle], entities.GetComponent<WorldTransform>(vehicle).Position, original.Simulation.CurrentTick, FormationTemplate.Compact,
            new() { Transport = TransportOrder.Board }).Accepted);
        original.Simulation.RunTicks(300, TestContext.Current.CancellationToken);
        Assert.True(entities.HasComponent<Passenger>(squad));
        Assert.Equal(enemy, entities.GetComponent<WeaponState>(squad).Target);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        using var restored = MatchPersistenceService.Restore(save, Resolve);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
        Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(replayed).ComputeSha256());
        string[] ends = [.. ((MatchRuntime[])[original, restored]).Select(static runtime =>
        {
            runtime.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
            return MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256();
        })];
        Assert.Equal(ends[0], ends[1]);
    }

    private static (EntityId Vehicle, EntityId Squad) Loaded(SolidObstacleTests.Town town, UnitId kind, UnitId? carrier = null, float x = -60)
    {
        EntityId vehicle = town.Unit(carrier ?? UnitIds.PatrolVehicle, Blue, new(x, 0, 60)), squad = town.Unit(kind, Blue, new(x, 0, 45));
        Order(town, [squad, vehicle], default, new() { Transport = TransportOrder.Board });
        Until(town, 400, () => town.Entities.HasComponent<Passenger>(squad));
        return (vehicle, squad);
    }

    private static int Shots(SolidObstacleTests.Town town, EntityId unit, int ticks)
    {
        int shots = 0;
        InventoryId stock = town.Entities.GetComponent<AmmunitionState>(unit).InventoryId;
        town.Match.Inventories.Add(stock, ResourceIds.Ammunition, town.Match.Inventories.GetAddableQuantity(stock, ResourceIds.Ammunition, 1000));
        ulong last = town.Entities.GetComponent<WeaponState>(unit).NextFireTick.Value;
        for (int tick = 0; tick < ticks; tick++)
        {
            town.Run(1);
            ulong next = town.Entities.GetComponent<WeaponState>(unit).NextFireTick.Value;
            if (next != last) shots++;
            last = next;
        }
        return shots;
    }

    private static void Order(SolidObstacleTests.Town town, EntityId[] units, Vector3 place, MoveShape? shape) =>
        town.Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, units, town.Ground(place), town.Match.Simulation.CurrentTick, shape: shape), town.Match.Simulation.CurrentTick.Next());

    private static void Until(SolidObstacleTests.Town town, int ticks, Func<bool> done)
    {
        for (int tick = 0; tick < ticks && !done(); tick++) town.Run(1);
        Assert.True(done());
    }
}
