using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Logistics;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class WreckRecoveryTests
{
    private const int Second = 20;
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void TenTankWrecksGiveExactlyAFifthOfTheirSteelAfterTransport()
    {
        using var field = new AirSupplyTests.Field();
        Vector3 place = field.Open(300);
        // Wrecks of both sides count.
        EntityId[] wrecks = Wrecks(field, 10, place, index => index % 2 == 0 ? Blue : Red);
        EntityId engineer = field.Unit(UnitIds.CombatEngineer, Blue, place + new Vector3(0, 0, -12));
        field.Unit(UnitIds.CargoTruck, Blue, field.Position(field.Core) + new Vector3(60, 0, 60));
        field.SetStock(ResourceIds.Steel, 100);
        double before = Total(field), stock = field.Stock(ResourceIds.Steel);
        double expected = 10 * .2 * field.Match.Services.UnitDefinitions[UnitIds.MainBattleTank].Costs.Single(cost => cost.ResourceId == ResourceIds.Steel).Quantity;
        LogisticsNetworkVersion version = field.Match.Logistics.Version;
        Recover(field, engineer, wrecks[0]);
        field.Until(260 * Second, () => !wrecks.Any(field.Entities.IsAlive), "all wrecks");
        field.Run(2);
        Assert.Equal(before + expected, Total(field), 6);
        Assert.Equal(stock, field.Stock(ResourceIds.Steel), 6);
        Assert.False(field.Entities.HasComponent<RecoverWreckOrder>(engineer));
        WreckRecoveryMetrics metrics = field.Match.Services.WreckRecovery.Metrics;
        Assert.Equal(10, metrics.Wrecks);
        Assert.Equal(expected, metrics.Steel, 6);

        // Trucks come as soon as a store wants the steel.
        WantSteel(field);
        field.Until(900 * Second, () => Math.Abs(field.Stock(ResourceIds.Steel) - stock - expected) < 1e-6, "delivery");
        field.Run(2);
        Assert.Empty(field.Crates());
        Assert.Equal(before + expected, Total(field), 6);
        // Trucks on other roads never had to look for a new way.
        Assert.Equal(version, field.Match.Logistics.Version);
        Assert.DoesNotContain(field.Match.Logistics.GetNodes(), node => node.Entity.IsValid && !field.Entities.IsAlive(node.Entity));
    }

    [Fact]
    public void RecoveryPausesUnderFireAndContinues()
    {
        using var field = new AirSupplyTests.Field();
        Vector3 place = field.Open(600);
        EntityId wreck = Wrecks(field, 1, place, _ => Red)[0];
        EntityId engineer = field.Unit(UnitIds.CombatEngineer, Blue, place + new Vector3(0, 0, -6));
        Recover(field, engineer, wreck);
        field.Until(20 * Second, () => Done(field, wreck) == 100, "first part");
        field.Entities.SetComponent(engineer, new SuppressionState(1, SuppressionLevel.Pinned, field.Now, field.Now));
        field.Run(10);
        uint paused = Done(field, wreck);
        Assert.InRange(paused, 100u, 101u);
        Assert.False(field.Entities.GetComponent<RecoverWreckOrder>(engineer).Working);
        field.Until(60 * Second, () => Done(field, wreck) > paused, "it goes on");
        field.Until(20 * Second, () => !field.Entities.IsAlive(wreck), "done");
        Assert.Equal(42, field.Inventories.GetQuantity(field.Entities.GetComponent<SupplyCrate>(Assert.Single(field.Crates())).InventoryId, ResourceIds.Steel), 9);
    }

    [Fact]
    public void AWreckTakesFifteenSecondsAlsoForTwoSquads()
    {
        using var field = new AirSupplyTests.Field();
        Vector3 place = field.Open(600);
        EntityId wreck = Wrecks(field, 1, place, _ => Red)[0];
        EntityId[] engineers = [field.Unit(UnitIds.CombatEngineer, Blue, place + new Vector3(-3, 0, -6)), field.Unit(UnitIds.CombatEngineer, Blue, place + new Vector3(3, 0, -6))];
        foreach (EntityId engineer in engineers) Recover(field, engineer, wreck);
        field.Until(20 * Second, () => Done(field, wreck) > 0, "start");
        SimulationTick start = field.Now;
        field.Until(20 * Second, () => !field.Entities.IsAlive(wreck), "done");
        Assert.InRange(field.Now.Value - start.Value, 298ul, 301ul);
        field.Run(5);
        Assert.Equal(0, field.Entities.GetComponentCount<RecoverWreckOrder>());
    }

    [Fact]
    public void TheCoverOfAWreckGoesWithIt()
    {
        using var field = new AirSupplyTests.Field();
        Vector3 place = field.Open(600), other = place + new Vector3(0, 0, 90);
        EntityId wreck = Wrecks(field, 1, place, _ => Red)[0];
        field.Run(3);
        Assert.True(HasCover(field, place));
        Recover(field, field.Unit(UnitIds.CombatEngineer, Blue, place + new Vector3(0, 0, -6)), wreck);
        field.Until(30 * Second, () => !field.Entities.IsAlive(wreck), "done");
        field.Run(2);
        Assert.False(HasCover(field, place));
        // A later wreck may get the same number.
        Wrecks(field, 1, other, _ => Red);
        field.Run(3);
        Assert.True(HasCover(field, other));
    }

    [Fact]
    public void SoldiersGiveNothingAndOtherOrdersEndTheWork()
    {
        using var field = new AirSupplyTests.Field();
        Vector3 place = field.Open(600);
        EntityId tank = Wrecks(field, 1, place, _ => Red)[0];
        EntityId squad = field.Unit(UnitIds.RifleSquad, Blue, place + new Vector3(0, 0, -8));
        Recover(field, squad, tank);
        field.Run(3);
        Assert.False(field.Entities.HasComponent<RecoverWreckOrder>(squad));
        field.Destroy(squad);
        field.Run(3);
        EntityId remains = All(field).First(wreck => field.Entities.GetComponent<UnitWreckPresentationIdentity>(wreck).UnitId == UnitIds.RifleSquad);
        EntityId engineer = field.Unit(UnitIds.CombatEngineer, Blue, place + new Vector3(0, 0, -8));
        Recover(field, engineer, remains);
        field.Run(3);
        Assert.False(field.Entities.HasComponent<RecoverWreckOrder>(engineer));
        Recover(field, engineer, tank);
        field.Until(20 * Second, () => Done(field, tank) == 60, "start");
        field.Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [engineer], field.Ground(place + new Vector3(0, 0, 40)), field.Now), field.Now.Next());
        field.Run(3);
        Assert.False(field.Entities.HasComponent<RecoverWreckOrder>(engineer));
        Assert.InRange(Done(field, tank), 60u, 62u);
    }

    [Fact]
    public void APileThatIsCapturedOrDestroyedCallsTheTrucksBack()
    {
        using var field = new AirSupplyTests.Field();
        Vector3 place = field.Open(300);
        EntityId wreck = Wrecks(field, 1, place, _ => Red)[0];
        field.Unit(UnitIds.CargoTruck, Blue, field.Position(field.Core) + new Vector3(60, 0, 60));
        field.SetStock(ResourceIds.Steel, 100);
        WantSteel(field);
        Recover(field, field.Unit(UnitIds.CombatEngineer, Blue, place + new Vector3(0, 0, -6)), wreck);
        field.Until(60 * Second, () => Coming(field) != 0, "a truck comes");
        EntityId pile = Assert.Single(field.Crates());
        InventoryId stock = field.Entities.GetComponent<SupplyCrate>(pile).InventoryId;
        AirSupplyRules.Own(field.Entities, pile, stock, Red);
        field.Run(2);
        Assert.Equal(0, Coming(field));
        Assert.Equal(42, field.Inventories.GetAvailableQuantity(stock, ResourceIds.Steel), 9);
        AirSupplyRules.Own(field.Entities, pile, stock, Blue);
        field.Until(60 * Second, () => Coming(field) != 0, "a truck comes again");
        field.Destroy(pile);
        field.Run(3);
        Assert.Equal(0, Coming(field));
        Assert.False(field.Entities.IsAlive(pile));
    }

    [Fact]
    public void SaveAndReplayDuringARecoveryGiveTheSameResult()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7713);
        MatchComposition basis = settings.Composition;
        EntityId engineer = default, wreck = default;
        MatchComposition composition = basis with { Key = "recovery-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 40);
            engineer = factory.Create(content.Units[UnitIds.CombatEngineer], place, Blue);
            wreck = entities.CreateEntity();
            entities.AddComponent(wreck, new WorldTransform(place + new Vector3(0, 1, 12), Quaternion.Identity, new(3.6f, 2.4f, 7)));
            entities.AddComponent(wreck, new VisualIdentity(1));
            entities.AddComponent(wreck, new UnitWreckPresentationIdentity(UnitIds.MainBattleTank, new(1)));
            return result;
        } };
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        CancellationToken token = TestContext.Current.CancellationToken;
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, token);
        original.Simulation.RunTicks(5, token);
        original.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [engineer], default, original.Simulation.CurrentTick, shape: new() { Recover = wreck }), original.Simulation.CurrentTick.Next());
        for (int tick = 0; tick < 40 * Second && !(original.Simulation.Entities.TryGetComponent(wreck, out WreckSalvage done) && done.DoneTicks == 120); tick++) original.Simulation.RunTicks(1, token);
        var save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        using var restored = MatchPersistenceService.Restore(save, Resolve);
        Assert.Equal(120u, restored.Simulation.Entities.GetComponent<WreckSalvage>(wreck).DoneTicks);
        original.Simulation.RunTicks(400, token);
        restored.Simulation.RunTicks(400, token);
        Assert.False(original.Simulation.Entities.IsAlive(wreck));
        Assert.Equal(1, original.Simulation.Entities.GetComponentCount<SalvagePile>());
        string expected = MatchAuthoritativeSnapshot.Capture(original).ComputeSha256();
        Assert.Equal(expected, MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
        Assert.Equal(expected, MatchAuthoritativeSnapshot.Capture(replayed).ComputeSha256());
        // An older program must not read an order that it does not know.
        Assert.Throws<MatchPersistenceException>(() => MatchPersistenceService.Restore(save with { SchemaVersion = 23 }, Resolve));
    }

    private static EntityId[] Wrecks(AirSupplyTests.Field field, int count, Vector3 place, Func<int, PlayerId> owner)
    {
        var tanks = new EntityId[count];
        for (int index = 0; index < count; index++)
        {
            tanks[index] = field.Unit(UnitIds.MainBattleTank, owner(index), place + new Vector3(count > 1 ? index % 5 * 12 - 24 : 0, 0, index / 5 * 14));
            field.Destroy(tanks[index]);
        }
        field.Run(3);
        EntityId[] wrecks = [.. tanks.Select(tank => All(field).Single(wreck => field.Entities.GetComponent<UnitWreckPresentationIdentity>(wreck).SourceEntity == tank))];
        Assert.All(wrecks, wreck => Assert.True(WreckRecovery.CanRecover(field.Entities, wreck)));
        return wrecks;
    }

    private static List<EntityId> All(AirSupplyTests.Field field)
    {
        var all = new List<EntityId>();
        foreach (EntityId wreck in field.Entities.Query<UnitWreckPresentationIdentity>(QueryIterationOrder.StableByEntityIndex)) all.Add(wreck);
        return all;
    }

    private static bool HasCover(AirSupplyTests.Field field, Vector3 place)
    {
        var spots = new List<CoverSpot>();
        field.Match.Services.Cover.FindSpots(place, 12, spots);
        return spots.Exists(static spot => spot.Kind == CoverKind.Wreck);
    }

    private static void WantSteel(AirSupplyTests.Field field) => field.Match.Simulation.SubmitCommand(
        new SetLogisticsStockPolicyCommand(field.Core, ResourceIds.Steel, 600, 800, 1000, field.Now, LogisticsStockPriority.High), field.Now.Next());

    private static void Recover(AirSupplyTests.Field field, EntityId engineer, EntityId wreck) =>
        field.Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [engineer], default, field.Now, shape: new() { Recover = wreck }), field.Now.Next());

    private static uint Done(AirSupplyTests.Field field, EntityId wreck) => field.Entities.TryGetComponent(wreck, out WreckSalvage work) ? work.DoneTicks : 0;

    private static double Total(AirSupplyTests.Field field) => field.Inventories.CaptureSnapshot().Inventories.Sum(item => field.Inventories.GetQuantity(item.InventoryId, ResourceIds.Steel));

    private static int Coming(AirSupplyTests.Field field)
    {
        int count = 0;
        foreach (EntityId truck in field.Entities.Query<CargoTransportOrder>())
            if (field.Match.Logistics.TryGetNode(field.Entities.GetComponent<CargoTransportOrder>(truck).Origin, out LogisticsNode node) && field.Entities.HasComponent<SalvagePile>(node.Entity)) count++;
        return count;
    }
}
