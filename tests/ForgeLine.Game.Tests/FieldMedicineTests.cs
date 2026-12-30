using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class FieldMedicineTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void AnAidStationInTheFieldTreatsForFreeAndSendsNewSoldiersForMaterial()
    {
        using var field = new FortificationTests.Field();
        EntityId squad = field.Place(Blue, field.Center + new Vector3(0, 0, 40));
        EntityId station = field.Build(BuildingIds.AidStation, field.Center);
        InventoryId stock = field.Entities.GetComponent<InventoryStorage>(station).InventoryId;
        Assert.False(field.Match.Inventories.Add(stock, ResourceIds.Fuel, 1).Succeeded);
        Hurt(field.Entities, squad, .25);
        field.Run(20);
        Assert.Equal(.25, Share(field.Entities, squad), 6);

        // An order without material still leads to the free treatment.
        Reinforce(field.Match, squad);
        field.Run(500);
        Assert.Equal(FieldMedicineRules.TreatmentLimit, Share(field.Entities, squad), 6);
        Assert.Equal(RepairRecoveryStatus.NoMaterial, field.Entities.GetComponent<RepairRecoveryState>(squad).Status);
        Assert.Equal(3, Soldiers(field.Entities, squad));

        Hurt(field.Entities, squad, .25);
        Assert.True(field.Match.Inventories.Add(stock, ResourceIds.Steel, 60).Succeeded && field.Match.Inventories.Add(stock, ResourceIds.Electronics, 30).Succeeded);
        UnitDefinition definition = field.Match.Services.UnitDefinitions[field.Entities.GetComponent<UnitIdentity>(squad).UnitId];
        double steel = Cost(definition, ResourceIds.Steel), electronics = Cost(definition, ResourceIds.Electronics);
        int ticks = 0;
        for (double last = .25; Share(field.Entities, squad) < 1; ticks++)
        {
            field.Run(1);
            double now = Share(field.Entities, squad);
            Assert.True(now >= last && ticks < 1000);
            last = now;
            Assert.Equal((now - .25) * steel, 60 - field.Match.Inventories.GetQuantity(stock, ResourceIds.Steel), 6);
            Assert.Equal((now - .25) * electronics, 30 - field.Match.Inventories.GetQuantity(stock, ResourceIds.Electronics), 6);
        }
        Assert.InRange(ticks, (int)definition.ProductionTicks, (int)definition.ProductionTicks * 3);
        Assert.Equal(4, Soldiers(field.Entities, squad));
        field.Run(2);
        Assert.False(field.Entities.HasComponent<ReinforceOrder>(squad) || field.Entities.HasComponent<RepairRecoveryState>(squad));
        double before = field.Match.Inventories.GetQuantity(stock, ResourceIds.Steel);
        field.Run(20);
        Assert.Equal(before, field.Match.Inventories.GetQuantity(stock, ResourceIds.Steel));
    }

    [Fact]
    public void AVehicleSendsTheSoldiersThatItCarriesAndRefillsAtADepot()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId vehicle = town.Unit(UnitIds.InfantryFightingVehicle, Blue, new(-60, 0, 60)), squad = town.Unit(UnitIds.RifleSquad, Blue, new(-60, 0, 0));
        ReinforcementProvider offer = town.Entities.GetComponent<ReinforcementProvider>(vehicle);
        Assert.Equal(24, town.Match.Inventories.GetQuantity(offer.InventoryId, ResourceIds.Steel));
        Hurt(town.Entities, squad, .25);
        Reinforce(town.Match, squad);
        // The order survives a fight, but nobody joins the squad under fire.
        town.Run(300);
        Assert.True(Share(town.Entities, squad) > .25);
        town.Entities.SetComponent(squad, town.Entities.GetComponent<SuppressionState>(squad) with { Level = SuppressionLevel.Suppressed, Value = .6 });
        double share = Share(town.Entities, squad);
        town.Run(1);
        Assert.Equal(share, Share(town.Entities, squad));
        town.Run(400);
        Assert.True(town.Match.Inventories.GetQuantity(offer.InventoryId, ResourceIds.Steel) < 24);
        Assert.True(Share(town.Entities, squad) > share);

        InventoryId depot = town.Match.Inventories.CreateInventory(new InventorySpecification(100));
        town.Match.Inventories.Add(depot, ResourceIds.Steel, 50);
        town.Match.Inventories.Add(depot, ResourceIds.Electronics, 50);
        double total = Total();
        EntityId source = town.Entities.CreateEntity();
        town.Entities.AddComponent(source, new WorldTransform(town.Position(vehicle) + new Vector3(10, 0, 0), Quaternion.Identity, Vector3.One));
        town.Entities.AddComponent(source, new SupplyProvider(depot, Blue, 20));
        town.Entities.SetComponent(squad, HealthState.Full(town.FullHealth(squad)));
        town.Run(200);
        Assert.Equal(24, town.Match.Inventories.GetQuantity(offer.InventoryId, ResourceIds.Steel), 6);
        Assert.Equal(total, Total(), 6);

        town.Match.Services.CombatRuntime.QueueHealthDestruction(new(EntityId.Invalid, vehicle, EntityId.Invalid, default, town.Position(vehicle), Vector3.UnitY, default));
        town.Run(3);
        Assert.False(town.Match.Inventories.Contains(offer.InventoryId));

        double Total() => town.Match.Inventories.GetQuantity(offer.InventoryId, ResourceIds.Steel) + town.Match.Inventories.GetQuantity(depot, ResourceIds.Steel);
    }

    [Fact]
    public void ARetreatLeadsSoldiersToTheNearestCareAndVehiclesToTheWorkshop()
    {
        using var field = new FortificationTests.Field();
        EntityId squad = field.Place(Blue, field.Center + new Vector3(0, 0, 40));
        EntityId core = field.Match.GetBase(Blue).CommandCore, tank = field.Unit(UnitIds.MainBattleTank, field.Center + new Vector3(20, 0, 40), Blue);
        Hurt(field.Entities, squad, .5);
        Hurt(field.Entities, tank, .5);
        // Without any care the squad can only get supply.
        Assert.Equal(core, Resolve([squad], out _).Provider);
        EntityId station = field.Build(BuildingIds.AidStation, field.Center);
        Assert.Equal((true, station, RetreatRecoveryReason.Care), Resolve([squad], out Vector3 place));
        Assert.InRange(Vector2.Distance(new(place.X, place.Z), new(field.Center.X, field.Center.Z)), 4, FieldMedicineRules.BuildingRangeMeters);
        Assert.Equal((true, core, RetreatRecoveryReason.RepairAndSupply), Resolve([tank], out _));
        // A group goes where most of its damaged units find help.
        Assert.Equal((true, station, RetreatRecoveryReason.Care), Resolve([squad, tank], out _));
        field.Submit(PlayerTacticalActionCommand.RetreatToRecovery(Blue, [squad], field.Match.Simulation.CurrentTick, FormationTemplate.Compact, field.Match.Intelligence, field.Match.Services.Weapons, field.Match.Services.ArtilleryWeapons));
        InventoryId stock = field.Entities.GetComponent<InventoryStorage>(station).InventoryId;
        field.Match.Inventories.Add(stock, ResourceIds.Steel, 60);
        field.Match.Inventories.Add(stock, ResourceIds.Electronics, 30);
        field.Run(900);
        Assert.Equal(1, Share(field.Entities, squad));
        Assert.Equal(.5, Share(field.Entities, tank));

        // The Steel of a workshop repairs no soldiers any more.
        Hurt(field.Entities, squad, .5);
        WorldTransform pose = field.Entities.GetComponent<WorldTransform>(squad);
        field.Entities.SetComponent(squad, pose with { Position = field.Ground(field.Position(core) + new Vector3(0, 0, 22)) + new Vector3(0, .9f, 0) });
        field.Entities.RemoveComponent<RetreatRecoveryState>(squad);
        field.Run(20);
        Assert.Equal(.5, Share(field.Entities, squad));

        (bool Found, EntityId Provider, RetreatRecoveryReason Reason) Resolve(EntityId[] units, out Vector3 destination)
        {
            bool found = RetreatRecoveryPlanner.TryResolve(field.Entities, Blue, units, out EntityId provider, out destination, out RetreatRecoveryReason reason);
            return (found, provider, reason);
        }
    }

    [Fact]
    public void AMedicFollowsTheSquadAndHealsTheWoundedButBringsNobodyBack()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId squad = town.Unit(UnitIds.RifleSquad, Blue, new(-60, 0, 60)), medic = town.Unit(UnitIds.FieldMedic, Blue, new(-60, 0, 20)), stranger = town.Unit(UnitIds.RifleSquad, Red, new(-60, 0, 30));
        town.Entities.SetComponent(squad, new FirePolicyState(FirePolicy.HoldFire));
        town.Entities.SetComponent(stranger, new FirePolicyState(FirePolicy.HoldFire));
        Assert.False(town.Entities.HasComponent<WeaponState>(medic));
        town.Run(200);
        Assert.InRange(Distance(), 1, 20);
        town.Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [squad], town.Ground(new(-60, 0, 140)), town.Match.Simulation.CurrentTick), town.Match.Simulation.CurrentTick.Next());
        town.Run(500);
        Assert.InRange(Distance(), 1, 20);

        // Two and a half soldiers become three, and it stays at three.
        town.Entities.SetComponent(squad, new HealthState(town.FullHealth(squad) * .6, town.FullHealth(squad)));
        for (int tick = 0; tick < 300 && Share(town.Entities, squad) < .7; tick++) town.Run(1);
        Assert.Equal(.75, Share(town.Entities, squad), 6);
        town.Run(200);
        Assert.Equal(.75, Share(town.Entities, squad), 6);

        // An order of the player goes first.
        Vector3 place = town.Ground(new(60, 0, 140));
        town.Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [medic], place, town.Match.Simulation.CurrentTick), town.Match.Simulation.CurrentTick.Next());
        town.Run(60);
        Assert.Equal(place, town.Entities.GetComponent<MovementOrder>(medic).WorldTarget);

        float Distance() => Vector3.Distance(town.Position(squad), town.Position(medic));
    }

    [Fact]
    public void AMedicPullsTheWoundedBehindCoverFirst()
    {
        using var town = new SolidObstacleTests.Town("apartment_brick", 0);
        town.Run(2);
        CoverSpot[] spots = town.Around(_ => true);
        Assert.NotEmpty(spots);
        Vector3 wall = spots[0].Position, away = new(spots[0].Facing.X, 0, spots[0].Facing.Y);
        Vector3 start = wall - away * 9;
        Vector3 offset = start - town.Ground(default);
        EntityId squad = town.Unit(UnitIds.RifleSquad, Blue, offset), medic = town.Unit(UnitIds.FieldMedic, Blue, offset + new Vector3(3, 0, 3));
        Hurt(town.Entities, squad, .6);
        bool dragged = false;
        for (int tick = 0; tick < 500 && Share(town.Entities, squad) < .7; tick++)
        {
            town.Run(1);
            if (town.Entities.GetComponent<MedicState>(medic).Phase != MedicPhase.Dragging) continue;
            dragged = true;
            Assert.True(town.Entities.HasComponent<FormationMovementConstraint>(medic));
        }
        Assert.True(dragged);
        Assert.False(town.Entities.HasComponent<FormationMovementConstraint>(medic));
        Assert.Equal(.75, Share(town.Entities, squad), 6);
        Assert.True(town.Match.Services.Cover.ProtectionAllAround(town.Position(medic)).DamageMultiplier < 1 || town.Match.Services.Cover.ProtectionAt(town.Position(medic)).DamageMultiplier < 1);
    }

    [Fact]
    public void ReinforcementSurvivesSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7568);
        MatchComposition basis = settings.Composition;
        EntityId squad = default, medic = default;
        MatchComposition composition = basis with { Key = "medicine-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 30);
            factory.Create(content.Units[UnitIds.InfantryFightingVehicle], place, Blue);
            medic = factory.Create(content.Units[UnitIds.FieldMedic], place + new Vector3(8, 0, -30), Blue);
            squad = factory.Create(content.Units[UnitIds.RifleSquad], place + new Vector3(0, 0, -26), Blue);
            Hurt(entities, squad, .3);
            return result;
        } };
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        var gateway = new PlayerCommandGateway(original.Simulation, original.Services.BuildingCommands, original.BattlefieldRuntime.MatchStateEntity, 8,
            intelligence: original.Intelligence, weapons: original.Services.Weapons, artilleryWeapons: original.Services.ArtilleryWeapons);
        original.Simulation.RegisterTickObserver(gateway);
        Run(5);
        EntityRegistry entities = original.Simulation.Entities;
        Assert.True(PlayerActionRequestDispatcher.TryDispatch(PlayerActionRequest.ReinforceSquads([squad, medic]), Blue, gateway, original.Simulation.CurrentTick, out PlayerCommandSubmissionReceipt receipt) && receipt.Accepted);
        Run(20);
        Assert.True(entities.HasComponent<ReinforceOrder>(squad));
        Assert.False(entities.HasComponent<ReinforceOrder>(medic));
        Check();
        Run(260);
        Assert.True(Share(entities, squad) > .3);
        Check();

        void Run(int ticks) => original.Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);

        void Check()
        {
            MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
            using var restored = MatchPersistenceService.Restore(save, Resolve);
            using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
            Assert.All((MatchRuntime[])[original, restored, replayed], runtime => Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256()));
        }
    }

    private static void Hurt(EntityRegistry entities, EntityId unit, double share)
    {
        double full = entities.GetComponent<HealthState>(unit).Maximum;
        entities.SetComponent(unit, new HealthState(full * share, full));
    }

    private static double Share(EntityRegistry entities, EntityId unit) => entities.GetComponent<HealthState>(unit) is var health ? health.Current / health.Maximum : 0;

    private static int Soldiers(EntityRegistry entities, EntityId unit) => (int)Math.Ceiling(Share(entities, unit) * FieldMedicineRules.SoldiersOf(entities.GetComponent<UnitIdentity>(unit).UnitId) - 1e-6);

    private static double Cost(UnitDefinition definition, ResourceId resource) => definition.Costs.Single(cost => cost.ResourceId == resource).Quantity;

    private static void Reinforce(MatchRuntime match, EntityId squad) =>
        match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [squad], match.Simulation.Entities.GetComponent<WorldTransform>(squad).Position, match.Simulation.CurrentTick,
            shape: new() { Reinforce = true }), match.Simulation.CurrentTick.Next());
}
