using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class SkirmishTransportTests
{
    private static readonly PlayerId Owner = new(1);

    [Fact]
    public void SquadsRideToAttacksOverALongDistanceAndGetOutBeforeTheGoal()
    {
        using MatchRuntime match = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation), seed: 2026);
        EntityRegistry entities = match.Simulation.Entities;
        var all = new List<EntityId>();
        Units(match, UnitIds.InfantryFightingVehicle, 2, all);
        EntityId[] squads = [.. Units(match, UnitIds.RifleSquad, 10, all)];
        Units(match, UnitIds.MainBattleTank, 4, all);
        Units(match, UnitIds.SupplyTruck, 3, all);
        Units(match, UnitIds.ScoutVehicle, 2, all);
        Units(match, UnitIds.MobileArtillery, 1, all);
        foreach (EntityId entity in entities.Query<SkirmishOpponentState>())
            if (entities.GetComponent<SkirmishOpponentController>(entity).Player == Owner)
                entities.SetComponent(entity, entities.GetComponent<SkirmishOpponentState>(entity) with { DeepOffensiveCommitted = true });
        var boarded = new Dictionary<EntityId, Vector3>();
        var ridden = new Dictionary<EntityId, float>();
        for (int tick = 0; tick < 6000 && ridden.Count < 4; tick += 10)
        {
            match.Simulation.RunTicks(10, TestContext.Current.CancellationToken);
            foreach (EntityId squad in squads)
            {
                if (!entities.IsAlive(squad)) continue;
                Vector3 position = entities.GetComponent<WorldTransform>(squad).Position;
                if (entities.HasComponent<Passenger>(squad)) boarded.TryAdd(squad, position);
                else if (boarded.TryGetValue(squad, out Vector3 start)) ridden.TryAdd(squad, Vector3.Distance(start, position));
            }
        }
        Assert.True(ridden.Count >= 4, $"{boarded.Count} got in, {ridden.Count} got out");
        Assert.All(ridden.Values, distance => Assert.True(distance > 300, $"{distance}"));
    }

    [Fact]
    public void DecimatedSquadsFillUpAgainWhenMaterialIsNear()
    {
        using MatchRuntime match = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation), seed: 2026);
        EntityRegistry entities = match.Simulation.Entities;
        var all = new List<EntityId>();
        Units(match, UnitIds.InfantryFightingVehicle, 3, all);
        EntityId[] squads = [.. Units(match, UnitIds.RifleSquad, 6, all)];
        double full = entities.GetComponent<HealthState>(squads[0]).Maximum;
        foreach (EntityId squad in squads[..2]) entities.SetComponent(squad, new HealthState(full * .4, full));
        // This one lost too little to leave the others.
        entities.SetComponent(squads[2], new HealthState(full * .8, full));
        var sent = new HashSet<EntityId>();
        for (int tick = 0; tick < 2400 && !squads[..2].All(squad => entities.GetComponent<HealthState>(squad).Current >= full); tick += 5)
        {
            match.Simulation.RunTicks(5, TestContext.Current.CancellationToken);
            Assert.All(squads, squad => Assert.True(entities.IsAlive(squad)));
            sent.UnionWith(squads.Where(entities.HasComponent<ReinforceOrder>));
        }
        Assert.Equal(squads[..2].ToHashSet(), sent);
        Assert.All(squads[..2], squad => Assert.Equal(full, entities.GetComponent<HealthState>(squad).Current));
        match.Simulation.RunTicks(3, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(squads, entities.HasComponent<ReinforceOrder>);
    }

    [Fact]
    public void AnEngineerClearsMinesThatTheTroopsHaveFound()
    {
        using MatchRuntime match = CentralDivideScenario.Create(CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation), seed: 2026);
        EntityRegistry entities = match.Simulation.Entities;
        var all = new List<EntityId>();
        Units(match, UnitIds.RifleSquad, 4, all);
        EntityId engineer = Units(match, UnitIds.CombatEngineer, 1, all)[0];
        Vector3 place = entities.GetComponent<WorldTransform>(engineer).Position;
        EntityId[] mines = [Mine(new(0, 0, 25)), Mine(new(16, 0, 25))];
        // Nobody has come close to this one.
        EntityId unknown = Mine(new(0, 0, 90));
        for (int tick = 0; tick < 1200 && mines.Any(entities.IsAlive); tick += 5) match.Simulation.RunTicks(5, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(mines, entities.IsAlive);
        Assert.True(entities.IsAlive(engineer));
        Assert.True(!entities.IsAlive(unknown) || Minefield.IsHiddenFrom(entities, unknown, Owner) || entities.HasComponent<ClearObstacleOrder>(engineer));

        EntityId Mine(Vector3 offset)
        {
            Vector3 middle = place + offset;
            Assert.True(match.Terrain.TrySampleHeight(middle.X, middle.Z, out middle.Y));
            EntityId entity = entities.CreateEntity();
            entities.AddComponent(entity, new WorldTransform(middle, Quaternion.Identity, Vector3.One));
            entities.AddComponent(entity, new SpatialPresence(new Vector3(7.45f, .15f, 1.95f), new(2, (ulong)ControllableEntityCategory.Building, ForgeLine.World.SpatialMobility.Passable)));
            entities.AddComponent(entity, new ControllableEntity(new PlayerId(2), ControllableEntityCategory.Building));
            entities.AddComponent(entity, new Fortification(FortificationKind.Minefield));
            entities.AddComponent(entity, new CompletedBuilding(BuildingIds.Minefield, new PlayerId(2), default));
            entities.AddComponent(entity, new Minefield(Minefield.MinesPerSegment, default, 0));
            return entity;
        }
    }

    private static List<EntityId> Units(MatchRuntime match, UnitId kind, int count, List<EntityId> all)
    {
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = entities.GetComponent<WorldTransform>(match.GetBase(Owner).CommandCore).Position;
        var units = new List<EntityId>();
        for (int i = 0; i < count; i++)
        {
            Vector3 place = home + new Vector3(80 + all.Count % 6 * 16, 0, 100 + all.Count / 6 * 16);
            Assert.True(match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
            EntityId unit = match.UnitFactory.Create(match.Services.UnitDefinitions[kind], place, Owner);
            InventoryId fuel = entities.GetComponent<UnitFuelState>(unit).InventoryId;
            match.Inventories.Add(fuel, ResourceIds.Fuel, match.Inventories.GetAddableQuantity(fuel, ResourceIds.Fuel, 1000));
            if (entities.TryGetComponent(unit, out AmmunitionState ammunition))
                match.Inventories.Add(ammunition.InventoryId, ResourceIds.Ammunition, match.Inventories.GetAddableQuantity(ammunition.InventoryId, ResourceIds.Ammunition, 1000));
            units.Add(unit);
            all.Add(unit);
        }
        return units;
    }
}
