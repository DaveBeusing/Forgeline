using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class SkirmishSalvageTests
{
    [Theory]
    [InlineData(0, 2, true)]
    [InlineData(40, 2, false)]
    [InlineData(0, 1, false)]
    public void WithoutSilicatesForALostExtractorTheOpponentDemolishesWhatItCanSpare(double silicates, int spareBuildings, bool demolishes) =>
        Check(silicates, [.. new[] { BuildingIds.LogisticsHub, BuildingIds.StorageDepot }.Take(spareBuildings)], demolishes);

    [Theory]
    [InlineData(4, true)]
    [InlineData(1, false)]
    public void OfManyPowerPlantsItSparesOne(int powerPlants, bool demolishes) =>
        Check(20, [.. Enumerable.Repeat(BuildingIds.PowerPlant, powerPlants)], demolishes, last: false);

    private static void Check(double silicates, BuildingId[] buildings, bool demolishes, bool last = true)
    {
        var settings = CentralDivideScenario.CreateSettings(MatchScenarioProfile.Validation);
        using var match = CentralDivideScenario.Create(settings with
        {
            OpponentConfigurations = new Dictionary<ulong, SkirmishOpponentConfiguration>(settings.OpponentConfigurations)
            {
                [1] = settings.OpponentConfigurations[1] with { ReactionCadenceTicks = 1 }
            }
        });
        EntityRegistry entities = match.Simulation.Entities;
        var side = match.GetBase(new ForgeLine.Game.PlayerId(1));
        double stored = match.Inventories.GetQuantity(side.StartingInventory, ResourceIds.Silicates);
        Assert.True(match.Inventories.Remove(side.StartingInventory, ResourceIds.Silicates, stored).Succeeded);
        if (silicates > 0) Assert.True(match.Inventories.Add(side.StartingInventory, ResourceIds.Silicates, silicates).Succeeded);
        var spare = new List<EntityId>();
        foreach (BuildingId id in buildings)
        {
            EntityId building = entities.CreateEntity();
            WorldTransform core = entities.GetComponent<WorldTransform>(side.CommandCore);
            entities.AddComponent(building, core with { Position = core.Position + new Vector3(0, 0, 90 + 40 * spare.Count) });
            entities.AddComponent(building, new CompletedBuilding(id, side.Player, SimulationTick.Zero));
            entities.AddComponent(building, entities.GetComponent<ControllableEntity>(side.CommandCore));
            entities.AddComponent(building, new PaidBuildingMaterials([.. match.Services.BuildingDefinitions[id].Costs]));
            spare.Add(building);
        }

        match.Simulation.RunTicks(4, TestContext.Current.CancellationToken);

        // The depot goes first. One hub alone would not pay for the extractor, so it stays.
        Assert.Equal(!demolishes, entities.IsAlive(last ? spare[^1] : spare[0]));
        if (!demolishes) Assert.All(spare, building => Assert.True(entities.IsAlive(building)));
        else Assert.True(match.Inventories.GetQuantity(side.StartingInventory, ResourceIds.Silicates) > 0);
    }
}
