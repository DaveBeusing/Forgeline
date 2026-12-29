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
        Vector3 home = entities.GetComponent<WorldTransform>(match.GetBase(Owner).CommandCore).Position;
        var all = new List<EntityId>();
        Units(UnitIds.InfantryFightingVehicle, 2);
        EntityId[] squads = [.. Units(UnitIds.RifleSquad, 10)];
        Units(UnitIds.MainBattleTank, 4);
        Units(UnitIds.SupplyTruck, 3);
        Units(UnitIds.ScoutVehicle, 2);
        Units(UnitIds.MobileArtillery, 1);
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

        List<EntityId> Units(UnitId kind, int count)
        {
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
}
