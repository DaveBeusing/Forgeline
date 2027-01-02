using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Logistics;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class OpponentForceMixTests
{
    private static readonly PlayerId Computer = new(1), Enemy = new(2);

    [Fact]
    public void TheDuelsKnowEveryUnitThatHasAPrice()
    {
        UnitDefinition[] units = [.. DirectorateContent.CreateUnitCatalog().Definitions.Where(static unit =>
            // The duels take place on the ground.
            !unit.Roles.Has(UnitRole.Drone) && !unit.IsHelicopter && !unit.IsAircraft)];
        // Every unit has at least one opponent that it can fight or that can fight it. Write the table of the duels again after a new unit.
        Assert.All(units, unit => Assert.Contains(units, enemy => UnitMatchups.Share(unit.Id, enemy.Id) is not null));
        Assert.True(UnitMatchups.Share(UnitIds.InfantryFightingVehicle, UnitIds.RifleSquad) > .9);
        Assert.Null(UnitMatchups.Share(UnitIds.MainBattleTank, UnitIds.RifleSquad));
        Assert.Null(UnitMatchups.Share(UnitIds.CargoTruck, UnitIds.SupplyTruck));
    }

    [Fact]
    public void ForTheSameTaskTheCheapestUnitWithAnAdvantageIsChosen()
    {
        UnitDefinition[] raiders = [.. DirectorateContent.CreateUnitCatalog().Definitions.Where(static unit => unit.Roles.Has(UnitRole.Raider))];
        Assert.Equal(UnitIds.PatrolVehicle, Best((UnitIds.CargoTruck, 3), (UnitIds.RifleSquad, 2)));
        Assert.Equal(UnitIds.LightTank, Best((UnitIds.CargoTruck, 3), (UnitIds.MainBattleTank, 2), (UnitIds.ScoutVehicle, 2)));
        // Nobody has an advantage here, so the better one is chosen.
        Assert.Equal(UnitIds.LightTank, Best((UnitIds.MainBattleTank, 1)));

        UnitId? Best(params (UnitId Unit, int Count)[] enemies) =>
            UnitMatchups.Choose(raiders, [.. enemies.Select(static enemy => KeyValuePair.Create(enemy.Unit, enemy.Count))])?.Id;
    }

    [Fact]
    public void AnEstablishedForceOrdersUnitsForWhatItHasIdentified()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: true);
        OpponentUnitChoice[] choices = Choices(match, 1500);
        Assert.Contains(choices, static choice => choice is { Unit: "directorate.unit.recon_team", Reason: OpponentUnitReason.WatchTheFront });
        Assert.Contains(choices, static choice => choice is { Unit: "directorate.unit.missile_carrier", Reason: OpponentUnitReason.KnownArmor });
        Assert.Contains(choices, static choice => choice is { Unit: "directorate.unit.assault_squad", Reason: OpponentUnitReason.KnownInfantry });
        Assert.Contains(choices, static choice => choice.Reason == OpponentUnitReason.RaidsOnSupply);
    }

    [Fact]
    public void EnemiesThatNobodyHasSeenChangeNothing()
    {
        using MatchRuntime match = Battle(new(), knownEnemies: false);
        OpponentUnitChoice[] choices = Choices(match, 800);
        Assert.Contains(choices, static choice => choice is { Unit: "directorate.unit.troop_truck", Reason: OpponentUnitReason.LongWays });
        Assert.DoesNotContain(choices, static choice => choice.Reason is OpponentUnitReason.KnownArmor or OpponentUnitReason.KnownInfantry or OpponentUnitReason.KnownStrongpoints);
    }

    [Fact]
    public void WithoutElectronicsOrWithTheToolSwitchedOffNoSpecialUnitIsOrdered()
    {
        using (MatchRuntime match = Battle(new() { Tools = OpponentTools.All & ~OpponentTools.SpecialUnits }, knownEnemies: true)) Assert.Empty(Choices(match, 800));
        using MatchRuntime poor = Battle(new(), knownEnemies: true, electronics: 0);
        Assert.Empty(Choices(poor, 800));
    }

    [Fact]
    public void EveryCommanderHasTasksOfItsOwn()
    {
        UnitRole[] favours = [.. OpponentCommanders.All.Select(static commander => commander.Policy.Favours)];
        Assert.DoesNotContain(UnitRole.None, favours);
        Assert.Equal(favours.Length, favours.Distinct().Count());
        // A role that no unit has would be a preference without effect.
        Assert.All(favours, favour => Assert.Contains(DirectorateContent.CreateUnitCatalog().Definitions, unit => unit.Roles.Has(favour)));
    }

    [Fact]
    public void TheWallWantsTankHuntersBeforeAnybodyHasSeenATank()
    {
        using MatchRuntime match = Battle(OpponentCommanders.Lead(new(), OpponentCommanderId.Wall), knownEnemies: false);
        Assert.Contains(Choices(match, 800), static choice => choice is { Unit: "directorate.unit.missile_carrier", Reason: OpponentUnitReason.Preference });
    }

    [Fact]
    public void ReconTeamsStandInFrontAndMissileCarriersBehindThem()
    {
        using MatchRuntime match = CentralDivideScenario.Create(2026UL, new() { Raids = new() { Enabled = false } });
        Vector3 home = Home(match, Computer), way = Vector3.Normalize((Home(match, Enemy) - home) with { Y = 0 });
        EntityId team = Create(match, UnitIds.ReconTeam, home + new Vector3(100, 0, 100)), carrier = Create(match, UnitIds.MissileCarrier, home + new Vector3(110, 0, 100));
        match.Simulation.RunTicks(1200, TestContext.Current.CancellationToken);
        float ahead = Ahead(team), behind = Ahead(carrier);
        Assert.True(ahead > behind + 40, $"{ahead} and {behind}");

        float Ahead(EntityId unit) => Vector3.Dot(match.Simulation.Entities.GetComponent<WorldTransform>(unit).Position - home, way);
    }

    private static OpponentUnitChoice[] Choices(MatchRuntime match, int ticks)
    {
        match.Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);
        return [.. match.Opponents.CaptureUnitChoices().Where(static choice => choice.Player == Computer.Value)];
    }

    /// <summary>A main force with its artillery, full stores, a barracks and a vehicle factory. The enemies stand in front of the base or far away.</summary>
    internal static MatchRuntime Battle(SkirmishOpponentConfiguration configuration, bool knownEnemies, double electronics = 6_000, bool mainForce = true)
    {
        MatchScenarioSettings scenario = CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation);
        scenario = scenario with { OpponentConfigurations = new Dictionary<ulong, SkirmishOpponentConfiguration>(scenario.OpponentConfigurations) { [Computer.Value] = configuration } };
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 2026) with
        {
            Scenario = scenario, Participants = CentralDivideScenario.CreateDefaultParticipants(true, false)
        };
        MatchRuntime match = MatchRuntime.Create(settings, TestContext.Current.CancellationToken);
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = Home(match, Computer);
        (UnitId Kind, int Count)[] force = [(UnitIds.ScoutVehicle, 2), (UnitIds.MainBattleTank, 4), (UnitIds.MobileArtillery, 2), (UnitIds.RifleSquad, 10), (UnitIds.MachineGunTeam, 2), (UnitIds.CombatEngineer, 1), (UnitIds.SupplyTruck, 4), (UnitIds.CargoTruck, 6)];
        if (!mainForce) force = [(UnitIds.ScoutVehicle, 2), (UnitIds.RifleSquad, 3), (UnitIds.CombatEngineer, 1), (UnitIds.SupplyTruck, 4), (UnitIds.CargoTruck, 6)];
        int index = 0;
        foreach (var (kind, count) in force)
            for (int i = 0; i < count; i++, index++) Create(match, kind, home + new Vector3(200 + index % 6 * 16, 0, 200 + index / 6 * 16));
        foreach ((TechnologyId technology, TechnologyCapabilityId capability) in new[] { (TechnologyIds.IndustrialStandardization, TechnologyCapabilityIds.FieldEngineering), (TechnologyIds.MechanizedSystems, TechnologyCapabilityIds.MechanizedSystems) })
        {
            entities.AddComponent(entities.CreateEntity(), new CompletedTechnology(Computer, technology, SimulationTick.Zero));
            entities.AddComponent(entities.CreateEntity(), new TechnologyCapabilityUnlock(Computer, capability, technology, SimulationTick.Zero));
        }
        InventoryId store = entities.GetComponent<InventoryStorage>(match.GetBase(Computer).CommandCore).InventoryId;
        match.Inventories.Remove(store, ResourceIds.Electronics, match.Inventories.GetAvailableQuantity(store, ResourceIds.Electronics));
        AddFacility(UnitProductionCapability.Infantry, 0);
        AddFacility(UnitProductionCapability.Vehicle | UnitProductionCapability.Logistics, 60);
        for (int i = 0; i < 10; i++)
            Create(match, i % 2 == 0 ? UnitIds.RifleSquad : UnitIds.MainBattleTank, knownEnemies ? home + new Vector3(330 + i * 14, 0, 330) : Home(match, Enemy) + new Vector3(i * 14 - 100, 0, -100), Enemy);
        return match;

        void AddFacility(UnitProductionCapability capability, float offset)
        {
            InventoryId input = match.Inventories.CreateInventory(new InventorySpecification(40_000));
            foreach (ResourceId resource in new[] { ResourceIds.Steel, ResourceIds.Fuel, ResourceIds.Ammunition }) match.Inventories.Add(input, resource, 6_000);
            if (electronics > 0) match.Inventories.Add(input, ResourceIds.Electronics, electronics);
            EntityId facility = entities.CreateEntity();
            entities.AddComponent(facility, new WorldTransform(home + new Vector3(offset, 0, 120), Quaternion.Identity, new Vector3(10)));
            entities.AddComponent(facility, new CompletedBuilding(capability == UnitProductionCapability.Infantry ? BuildingIds.Barracks : BuildingIds.VehicleFactory, Computer, SimulationTick.Zero));
            entities.AddComponent(facility, new InventoryStorage(input));
            entities.AddComponent(facility, new PowerNetworkMembership(new(9_000 + (uint)offset)));
            entities.AddComponent(facility, new PowerGenerator(200));
            entities.AddComponent(facility, new PowerConsumer(demand: 10));
            entities.AddComponent(facility, new UnitProductionFacility(input, capability, Computer, new Vector3(0, 0, 14), SimulationTick.Zero));
        }
    }

    internal static Vector3 Home(MatchRuntime match, PlayerId player) => match.Simulation.Entities.GetComponent<WorldTransform>(match.GetBase(player).CommandCore).Position;

    internal static EntityId Create(MatchRuntime match, UnitId kind, Vector3 place, PlayerId? owner = null)
    {
        Assert.True(match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
        return match.UnitFactory.Create(match.Services.UnitDefinitions[kind] with { InitialFuelFraction = 1, InitialAmmunitionFraction = 1 }, place, owner ?? Computer);
    }
}
