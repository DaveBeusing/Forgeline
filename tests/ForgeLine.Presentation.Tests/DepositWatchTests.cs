using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Intelligence;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class DepositWatchTests
{
    private const int Rate = 20;
    private static readonly PlayerId Player = new(1);
    private static readonly FactionId Own = new(1), Other = new(2);

    [Theory]
    [InlineData(7.5)] [InlineData(5)] [InlineData(1.3)]
    public void TheMinutesMatchTheTimeUntilTheDepositIsEmpty(double rate)
    {
        var field = new Field();
        EntityId deposit = field.Deposit(ResourceIds.FerrousOre, 0, 900);
        field.Extractor(deposit, Own);
        field.Run(10);
        Assert.Null(field.View(deposit).Left);

        var shown = new List<(double Time, double Left)>();
        double time = 0;
        while (field.View(deposit).Remaining > 0)
        {
            field.Extract(deposit, rate);
            field.Run(1);
            time++;
            if (field.View(deposit).Left is { } left) shown.Add((time, left.TotalSeconds));
        }
        Assert.InRange(shown[0].Time, 5, 7);
        Assert.All(shown.Where(item => time - item.Time > 20), item => Assert.InRange(item.Left / (time - item.Time), .9, 1.1));
        Assert.Equal(TimeSpan.Zero, field.View(deposit).Left);
    }

    [Fact]
    public void WhatTheEnemyTakesOutOfSightChangesNothing()
    {
        var field = new Field();
        EntityId deposit = field.Deposit(ResourceIds.Volatiles, 2000, 1000);
        Assert.Equal((1000, MapSide.Unknown, null, false), (field.Run(1).Remaining, field.View(deposit).Holder, field.View(deposit).Seen, field.View(deposit).IsCurrent));

        field.See(deposit);
        SimulationTick seen = field.Tick;
        field.Run(1);
        EntityId extractor = field.Extractor(deposit, Other);
        DepositView before = field.View(deposit);
        for (int second = 0; second < 30; second++) { field.Extract(deposit, 10); field.Run(1); }
        Assert.Equal(before, field.View(deposit));
        Assert.Equal((1000, MapSide.Unknown, false), (before.Remaining, before.Holder, before.IsCurrent));
        Assert.True(before.Seen >= seen);

        // The ground is in sight, but the building is not identified yet.
        field.See(deposit);
        Assert.Equal((700, MapSide.Unknown), (field.View(deposit).Remaining, field.View(deposit).Holder));
        field.See(deposit, extractor);
        Assert.Equal(MapSide.Enemy, field.View(deposit).Holder);

        // It also stays when the extractor falls and nobody is there.
        field.Run(1);
        field.Entities.DestroyEntity(extractor);
        field.Run(5);
        Assert.Equal((700, MapSide.Enemy, false), (field.View(deposit).Remaining, field.View(deposit).Holder, field.View(deposit).IsCurrent));
        field.See(deposit);
        Assert.Equal(MapSide.Unknown, field.View(deposit).Holder);
    }

    [Fact]
    public void TheWarningComesThreeMinutesBeforeTheEndAndLeadsToTheNearestFreeDeposit()
    {
        var field = new Field();
        EntityId empty = field.Deposit(ResourceIds.FerrousOre, 0, 2000), near = field.Deposit(ResourceIds.FerrousOre, 500, 2000),
            far = field.Deposit(ResourceIds.FerrousOre, 3000, 2000), other = field.Deposit(ResourceIds.Silicates, 200, 2000), unseen = field.Deposit(ResourceIds.FerrousOre, 300, 2000);
        field.Extractor(empty, Own);
        EntityId foreign = field.Extractor(near, Other);
        field.See(near, foreign); field.See(far); field.See(other);
        while (field.Watch.Warning is null && field.View(empty).Remaining > 0) { field.Extract(empty, 5); field.Run(1); }
        DepositWarning warning = field.Watch.Warning!.Value;
        Assert.InRange(field.View(empty).Remaining, 5 * 170, 5 * 181);
        Assert.Equal(field.View(far).Position, warning.Position);
        Assert.Equal("DEPOSIT RUNS OUT / Ferrous Ore / NEXT FREE ONE", warning.Label);

        // A wait for a truck does not end the warning. Another extractor on a full deposit does not start one.
        field.Run(90);
        Assert.Equal(warning, field.Watch.Warning);
        field.Entities.DestroyEntity(foreign);
        field.See(near);
        Assert.Equal(field.View(near).Position, field.Watch.Warning!.Value.Position);
        Assert.NotEqual(field.View(unseen).Position, warning.Position);
        while (field.View(empty).Remaining > 0) { field.Extract(empty, 5); field.Run(1); }
        Assert.Null(field.Watch.Warning);
    }

    [Theory]
    [InlineData("en-US", "Deposit runs out: Ferrous Ore, next free one")] [InlineData("de-DE", "Vorkommen bald leer: Eisenerz, nächstes freies")]
    public void TheWarningUsesTheWordsOfThePlayer(string language, string expected)
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        try { Assert.Equal(expected, HudText.Say("DEPOSIT RUNS OUT / Ferrous Ore / NEXT FREE ONE")); }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    [Fact]
    public void TheOverviewListsOwnDepositsByTheTimeThatIsLeftAndLeadsToTheExtractor()
    {
        static DepositView View(uint id, double remaining, double? seconds, uint extractor) => new(new(id, 1), ResourceIds.FerrousOre, "Ferrous Ore", default, remaining, 1000,
            MapSide.Own, extractor == 0 ? default : new(extractor, 1), seconds is { } left ? TimeSpan.FromSeconds(left) : null, new(4), true);
        var snapshot = GlobalProductionTests.Snapshot(new(50, 1));
        GlobalProductionSnapshot data = GlobalProductionSnapshot.Resolve(snapshot)!;
        data.Deposits = DepositView.Own([View(1, 400, null, 51), View(2, 800, 500, 50), View(3, 900, 90, 52), View(4, 1000, null, 0), View(5, 0, null, 53)]);
        Assert.Equal([5u, 3u, 2u, 1u], data.Deposits.Select(static item => item.Deposit.Index));

        var controller = new GlobalProductionController(GameplayBindingRegistry.Default);
        controller.Open();
        var input = new InputState();
        var layout = GameplayHudLayout.Create(1600, 900, 96);
        controller.Update(input, snapshot, layout, [], false);
        while (controller.View.Filter != GlobalProductionFilter.Deposits) Click(1);
        // Only the extractor in the third row is part of the snapshot.
        Assert.False(Click(11).Navigate.IsValid);
        Assert.Equal(new EntityId(50, 1), Click(12).Navigate);
        Click(2);
        Assert.Equal(0, controller.View.Page);
        Click(1);
        Assert.Equal(GlobalProductionFilter.All, controller.View.Filter);

        GlobalProductionInteraction Click(int control)
        {
            HudRect key = GlobalProductionLayout.Control(layout, control);
            GlobalProductionTests.Edge(input, PlatformInputEventKind.MouseButtonDown, key); controller.Update(input, snapshot, layout, [], false);
            GlobalProductionTests.Edge(input, PlatformInputEventKind.MouseButtonUp, key);
            return controller.Update(input, snapshot, layout, [], false);
        }
    }

    private sealed class Field
    {
        private readonly FactionIntelligenceStore _sight = new();
        private readonly ResourceCatalog _resources = InitialResourceDefinitions.CreateCatalog();
        internal EntityRegistry Entities { get; } = new();
        internal DepositWatch Watch { get; } = new();
        internal SimulationTick Tick { get; private set; } = new(1);

        internal DepositView View(EntityId deposit) => Watch.Current.Single(item => item.Deposit == deposit);

        internal EntityId Deposit(ResourceId resource, float x, double amount)
        {
            EntityId entity = Entities.CreateEntity();
            Entities.AddComponent(entity, new WorldTransform(new(x, 0, 0), Quaternion.Identity, Vector3.One));
            Entities.AddComponent(entity, new ResourceDeposit(resource, new(new(x - 20, -1, -20), new(x + 20, 1, 20)), amount, 10));
            return entity;
        }

        internal EntityId Extractor(EntityId deposit, FactionId owner)
        {
            EntityId entity = Entities.CreateEntity();
            Entities.AddComponent(entity, new ResourceExtractor(deposit, Entities.GetComponent<ResourceDeposit>(deposit).ResourceId, 10, owner));
            return entity;
        }

        internal void Extract(EntityId deposit, double amount)
        {
            ResourceDeposit now = Entities.GetComponent<ResourceDeposit>(deposit);
            Entities.SetComponent(deposit, ResourceDeposit.Restore(now.ResourceId, now.Bounds, now.TotalQuantity, Math.Max(0, now.RemainingQuantity - amount), now.BaseExtractionRatePerSecond));
        }

        internal DepositView Run(int seconds)
        {
            for (int i = 0; i < seconds; i++) { Tick = new(Tick.Value + Rate); _sight.BeginTick(Tick); Update(); }
            return Watch.Current[0];
        }

        internal void See(EntityId deposit, EntityId? identified = null)
        {
            Tick = new(Tick.Value + Rate);
            _sight.BeginTick(Tick);
            Vector3 place = Entities.GetComponent<WorldTransform>(deposit).Position;
            _sight.MarkVisibleCircle(Own, place, 60);
            if (identified is { } extractor) _sight.Observe(Own, extractor, new(Other, 700), place, IntelligenceState.Identified, Tick);
            Update();
        }

        private void Update() => Watch.Update(Entities, Tick, new(7), Player, _sight, _resources, Rate);
    }
}
