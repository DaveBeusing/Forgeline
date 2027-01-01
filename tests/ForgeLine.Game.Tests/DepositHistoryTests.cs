using System.Text.Json;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class DepositHistoryTests
{
    private const ulong Minute = DepositHistoryObserver.SampleTicks;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static MatchRuntime Start(ulong seed) => MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, seed), Token);

    private static List<EntityId> Find<T>(MatchRuntime match) where T : struct
    {
        var found = new List<EntityId>();
        foreach (EntityId entity in match.Simulation.Entities.Query<T>()) found.Add(entity);
        return found;
    }

    [Fact]
    public void AMatchWithTheRecordingStaysTheSame()
    {
        using MatchRuntime watched = Start(61), plain = Start(61);
        var history = new DepositHistoryObserver(watched);
        for (ulong tick = 0; tick < 2 * Minute; tick++)
        {
            watched.Simulation.AdvanceOneTick();
            history.Observe();
            plain.Simulation.AdvanceOneTick();
        }
        _ = history.Capture();

        Assert.Equal(MatchAuthoritativeSnapshot.Capture(plain).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(watched).ComputeSha256());
    }

    [Fact]
    public void EveryQuantityIsAccountedFor()
    {
        using MatchRuntime match = Start(62);
        var history = new DepositHistoryObserver(match);
        for (ulong tick = 0; tick < 3 * Minute; tick++)
        {
            match.Simulation.AdvanceOneTick();
            history.Observe();
        }
        history.Observe(); // No tick has passed.
        DepositHistory found = history.Capture();

        Assert.Equal(3 * Minute, found.EndTick);
        Assert.Equal(match.Battlefield.Resources.Select(static deposit => deposit.Key), found.Deposits.Select(static deposit => deposit.Key));
        Assert.Equal(3 * 2 * match.Services.Resources.Count, found.Flow.Count);
        string ore = match.Services.Resources[ResourceIds.FerrousOre].Key;
        double taken = found.Deposits.Where(deposit => deposit.Resource == ore).Sum(static deposit => deposit.TotalQuantity - deposit.RemainingQuantity);
        Assert.True(taken > 0);
        Assert.Equal(taken, found.Flow.Where(sample => sample.Resource == ore).Sum(static sample => sample.Income), 6);
        // Plants turn ten units of ore into ten units of steel.
        string steel = match.Services.Resources[ResourceIds.Steel].Key;
        double made = Find<ProductionFacility>(match)
            .Select(plant => match.Simulation.Entities.GetComponent<ProductionFacility>(plant))
            .Where(static plant => (plant.Capabilities & ProductionCapability.SteelProcessing) != 0).Sum(static plant => plant.TotalOutputQuantity);
        Assert.Equal(made, found.Flow.Where(sample => sample.Resource == steel).Sum(static sample => sample.Income), 6);
        Assert.All(found.Deposits, static deposit => Assert.Equal(deposit.ExtractorTicks, deposit.WorkingTicks + (ulong)deposit.IdleTicks.Sum(static idle => (long)idle.Ticks)));
        Assert.Equal(JsonSerializer.Serialize(found), JsonSerializer.Serialize(JsonSerializer.Deserialize<DepositHistory>(JsonSerializer.Serialize(found))));
    }

    [Fact]
    public void ADepositShowsWhenItIsHalfEmptyAndEmpty()
    {
        using MatchRuntime match = Start(63);
        EntityRegistry entities = match.Simulation.Entities;
        for (int i = 0; i < 40; i++) match.Simulation.AdvanceOneTick();
        EntityId deposit = match.BattlefieldRuntime.ResourceEntities[0];
        ResourceDeposit state = entities.GetComponent<ResourceDeposit>(deposit);
        entities.SetComponent(deposit, ResourceDeposit.Restore(state.ResourceId, state.Bounds, 20, 20, state.BaseExtractionRatePerSecond, state.Richness));
        EntityId extractor = entities.CreateEntity();
        entities.AddComponent(extractor, new ResourceExtractor(deposit, state.ResourceId, 20, new FactionId(1)));
        var history = new DepositHistoryObserver(match);
        for (int i = 0; i < 100; i++)
        {
            match.Simulation.AdvanceOneTick();
            history.Observe();
        }

        DepositRecord record = history.Capture().Deposits[0];
        Assert.Equal(41UL, record.FirstExtractedTick);
        Assert.True(record.FirstExtractedTick < record.HalfEmptyTick && record.HalfEmptyTick < record.EmptyTick);
        Assert.Equal(0, record.RemainingQuantity);
        // The time after the last unit does not count as standing still.
        Assert.Equal(record.EmptyTick - 40, record.ExtractorTicks);
    }

    [Fact]
    public void AWaitingPlantWithoutOreAnywhereIsAShortage()
    {
        using MatchRuntime match = Start(64);
        EntityRegistry entities = match.Simulation.Entities;
        // The first ore builds the plant.
        while (!Find<ProductionFacility>(match).Exists(plant => entities.GetComponent<CompletedBuilding>(plant).Owner.Value == 1 &&
            (entities.GetComponent<ProductionFacility>(plant).Capabilities & ProductionCapability.SteelProcessing) != 0)) match.Simulation.RunTicks(20, Token);
        foreach (EntityId extractor in Find<ResourceExtractor>(match)) entities.RemoveComponent<ResourceExtractor>(extractor);
        var history = new DepositHistoryObserver(match);
        for (ulong tick = 0; tick < 2 * Minute; tick++)
        {
            foreach (EntityId plant in Find<CompletedBuilding>(match))
                if (entities.GetComponent<CompletedBuilding>(plant).Owner.Value == 1) Empty(plant);
            match.Simulation.AdvanceOneTick();
            history.Observe();
        }

        ResourceShortage[] shortages = [.. history.Capture().Shortages];
        string ore = match.Services.Resources[ResourceIds.FerrousOre].Key;
        ResourceShortage first = Assert.Single(shortages, shortage => shortage.Player == 1 && shortage.Resource == ore);
        Assert.NotNull(first.FirstTick);
        Assert.True(first.TotalTicks >= DepositHistoryObserver.LeastShortageTicks);
        // The other side still has its first store.
        Assert.Null(Assert.Single(shortages, shortage => shortage.Player == 2 && shortage.Resource == ore).FirstTick);

        void Empty(EntityId building)
        {
            if (entities.TryGetComponent(building, out InventoryStorage storage)) Take(storage.InventoryId);
            if (entities.TryGetComponent(building, out ProductionFacility plant)) Take(plant.InputInventory);
        }

        void Take(InventoryId inventory)
        {
            double left = match.Inventories.GetAvailableQuantity(inventory, ResourceIds.FerrousOre);
            if (left > 0) match.Inventories.Remove(inventory, ResourceIds.FerrousOre, left);
        }
    }
}
