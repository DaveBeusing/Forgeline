using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;
using static ForgeLine.Presentation.Tests.OverviewSymbolTests;

namespace ForgeLine.Presentation.Tests;

public sealed class AirDisplayTests
{
    private const int TicksPerSecond = 20;
    private static readonly PlayerId Local = new(1), Foreign = new(2);
    private static readonly FactionId Own = new(1), Other = new(2);
    private static readonly SimulationSessionId Session = new(1);
    private static readonly Vector3 Home = new(2000, 0, 2000);

    [Fact]
    public void WhatFliesHasItsOwnSymbolBesideWhatStandsBelowIt()
    {
        Vector3 at = new(2000, 0, 2000);
        var snapshot = Snapshot([
            Unit(1, at, Local), Flying(2, at + Vector3.UnitY * 60, Local),
            Unit(3, at, Foreign), Flying(4, at + Vector3.UnitY * 60, Foreign)]);
        var symbols = new OverviewSymbols();
        symbols.Update(snapshot, Camera(4000), Local, 1920, 1080, 1);
        var all = symbols.Symbols.ToArray();
        Assert.Equal([OverviewSymbolKind.Unit, OverviewSymbolKind.AirUnit, OverviewSymbolKind.EnemyUnit, OverviewSymbolKind.EnemyAirUnit],
            all.Select(symbol => symbol.Kind).Order());
        Assert.All(all, symbol => Assert.Equal(symbol.Representative.Index is 2 or 4, symbol.IsAir));

        RtsMinimapSymbol[] map = [.. Minimap(snapshot)];
        Assert.Equal([2u, 4u], map.Where(symbol => symbol.IsAir).Select(symbol => symbol.Entity.Index).Order());
    }

    [Fact]
    public void AnEnemyInTheAirKeepsItsOwnMarkerInFrontOfOneOnTheGround()
    {
        RtsCamera camera = Camera(600);
        Vector3 above = new(2048, 60, 2048);
        // The ground unit stands on the same line of sight, so both share one spot of the screen.
        Vector3 view = Vector3.Normalize(above - camera.Position), behind = above + view * (60 / -view.Y);
        var markers = new InfantryMarkers();
        markers.Update(Snapshot([Flying(1, above, Foreign), Unit(2, behind, Foreign)]), camera, Local, [], UnitHighlightMode.All,
            new(0, 0, 1920, 1080), 1, 1920, 1080);
        Assert.Equal([false, true], markers.Markers.ToArray().Where(marker => !marker.Small).Select(marker => marker.Air).Order());
    }

    [Fact]
    public void AnUnknownContactInTheAirShowsNothingButThatItFlies()
    {
        var intelligence = Knowledge(1, store =>
        {
            store.Observe(Own, new(3, 1), new(Other, 700), new(2500, 60, 2500), IntelligenceState.Detected, store.CurrentTick, isAir: true);
            store.Hear(Own, new(4, 1), new(1000, 60, 1000), store.CurrentTick);
            store.Observe(Own, new(5, 1), new(Other, 700), new(3000, 0, 1000), IntelligenceState.Detected, store.CurrentTick);
        });
        var snapshot = Snapshot([], intelligence);
        var symbols = new OverviewSymbols();
        symbols.Update(snapshot, Camera(8000), Local, 1920, 1080, 1);
        var all = symbols.Symbols.ToArray();
        Assert.Equal(2, all.Count(symbol => symbol.Kind == OverviewSymbolKind.AirContact));
        Assert.Single(all, symbol => symbol.Kind == OverviewSymbolKind.Contact);
        Assert.All(all, symbol =>
        {
            Assert.True(symbol.IsContact);
            Assert.Equal(EntityId.Invalid, symbol.Representative);
            Assert.Equal((RtsUiIcon.SymbolUnidentified, MapSide.Unknown), (symbol.Icon, symbol.Side));
        });

        RtsMinimapSymbol[] map = [.. Minimap(snapshot)];
        Assert.Equal(2, map.Count(symbol => symbol.IsAir));
        Assert.All(map, symbol => Assert.Equal((EntityId.Invalid, RtsUiIcon.MinimapDetectedContact, MapSide.Unknown), (symbol.Entity, symbol.Icon, symbol.Side)));
    }

    [Fact]
    public void TheGroundMarkEndsBelowTheUnitAndASoundOnlyMarksAnArea()
    {
        var terrain = new Hill();
        static Vector3 At(float x, float z, float height) => new(x, Hill.Height(x) + height, z);
        Vector3 unit = At(900, 760, 60), heard = At(2000, 2000, 60);
        var draw = new DebugDraw();
        draw.Enabled = false;

        AirGroundMarks.Draw(draw, World([Unit(1, unit, Local), Flying(2, unit, Foreign)]),
            1, terrain, Local, new());
        DebugLine pole = Assert.Single(draw.Lines.ToArray(), line => MathF.Abs(line.Start.Y - line.End.Y) > 30);
        Assert.Equal(unit, pole.End);
        Assert.Equal(new Vector2(unit.X, unit.Z), new Vector2(pole.Start.X, pole.Start.Z));
        Assert.InRange(pole.Start.Y - Hill.Height(unit.X), 0, 1);

        draw.Clear();
        AirGroundMarks.Draw(draw, World([], Knowledge(1, store => store.Hear(Own, new(4, 1), heard, store.CurrentTick))), 1, terrain, Local, new());
        Assert.NotEmpty(draw.Lines.ToArray());
        Assert.DoesNotContain(draw.Lines.ToArray(), line => MathF.Abs(line.Start.Y - line.End.Y) > 1);

        // The last place of something that flies soon means nothing any more.
        float Strength(ulong age)
        {
            draw.Clear();
            AirGroundMarks.Draw(draw, World([], Knowledge(1, store =>
            {
                store.Hear(Own, new(4, 1), heard, store.CurrentTick);
                store.BeginTick(new(1 + age));
            })), 1, terrain, Local, new());
            return draw.Lines.IsEmpty ? 0 : draw.Lines[0].Color.W;
        }
        Assert.True(Strength(0) > Strength(1) && Strength(1) > Strength(AirGroundMarks.FadeTicks / 2) && Strength(AirGroundMarks.FadeTicks / 2) > 0);
        Assert.Equal(0, Strength(AirGroundMarks.FadeTicks));
        PresentationSnapshot Later(ulong age) => World([], Knowledge(1, store =>
        {
            store.Hear(Own, new(4, 1), heard, store.CurrentTick);
            store.BeginTick(new(1 + age));
        })).CurrentSnapshot!;
        Assert.Single(Minimap(Later(1)), static symbol => symbol.Kind == RtsMinimapSymbolKind.DetectedContact);
        Assert.DoesNotContain(Minimap(Later(AirGroundMarks.FadeTicks)), static symbol => symbol.Kind == RtsMinimapSymbolKind.DetectedContact);

        draw.Clear();
        draw.Enabled = false;
        AirGroundMarks.Draw(draw, World([Unit(1, unit, Local)]), 1, terrain, Local, new());
        Assert.Empty(draw.Lines.ToArray());
        Assert.False(draw.Enabled);
    }

    [Theory]
    [InlineData(0, -900, "NORTH")]
    [InlineData(900, -900, "NORTHEAST")]
    [InlineData(900, 0, "EAST")]
    [InlineData(900, 900, "SOUTHEAST")]
    [InlineData(0, 900, "SOUTH")]
    [InlineData(-900, 900, "SOUTHWEST")]
    [InlineData(-900, 0, "WEST")]
    [InlineData(-900, -900, "NORTHWEST")]
    [InlineData(-10, -900, "NORTH")]
    public void TheWarningNamesTheDirectionFromTheCommandCore(float x, float z, string direction)
    {
        FactionIntelligenceSnapshot intelligence = Seen(1, Home + new Vector3(x, 60, z));
        AirAttackAlert alert = Assert.NotNull(new AirAttackTracker().Update(Session, Local, intelligence, Home, TicksPerSecond));
        Assert.Equal("AIR ATTACK / " + direction, alert.Label);
        // It leads to the rough place that is known, not to the true one.
        Assert.Equal(Assert.Single(intelligence.Contacts).LastKnownPosition, alert.Position);
    }

    [Fact]
    public void OnlyKnownAndFreshContactsInTheAirWarn()
    {
        var tracker = new AirAttackTracker();
        Vector3 enemy = Home + new Vector3(900, 60, 0);
        Assert.Null(tracker.Update(Session, Local, Knowledge(1, _ => { }), Home, TicksPerSecond));
        Assert.Null(tracker.Update(Session, Local, Knowledge(1, store =>
            store.Observe(Own, new(3, 1), new(Other, 700), enemy, IntelligenceState.Identified, store.CurrentTick)), Home, TicksPerSecond));

        // What the other side knows stays with the other side.
        Assert.Null(tracker.Update(Session, Local, Knowledge(1, store =>
            store.Observe(Other, new(3, 1), new(Own, 700), enemy, IntelligenceState.Identified, store.CurrentTick, isAir: true)), Home, TicksPerSecond));

        var store = new FactionIntelligenceStore();
        store.BeginTick(new(1));
        store.Observe(Own, new(3, 1), new(Other, 700), enemy, IntelligenceState.Detected, store.CurrentTick, isAir: true);
        AirAttackAlert? At(ulong tick)
        {
            store.BeginTick(new(tick));
            return tracker.Update(Session, Local, store.Capture(Own, Bounds), Home, TicksPerSecond);
        }
        Assert.NotNull(At(2));
        Assert.NotNull(At(1 + AirAttackTracker.FreshSeconds * TicksPerSecond));
        Assert.Null(At(2 + AirAttackTracker.FreshSeconds * TicksPerSecond));
    }

    [Fact]
    public void AShortPauseKeepsTheWarningAndALongOneStartsANewWave()
    {
        var tracker = new AirAttackTracker();
        Vector3 enemy = Home + new Vector3(900, 60, 0);
        ulong Wave(ulong tick) => Assert.NotNull(tracker.Update(Session, Local, Seen(tick, enemy), Home, TicksPerSecond)).Cause;
        ulong first = Wave(10);
        Assert.Equal(first, Wave(10 + AirAttackTracker.PauseSeconds * TicksPerSecond));
        Assert.NotEqual(first, Wave(11 + 2 * AirAttackTracker.PauseSeconds * TicksPerSecond));
    }

    [Fact]
    public void TheClosestAttackerCountsAndWithoutACommandCoreThereIsNoDirection()
    {
        Vector3 far = Home + new Vector3(0, 60, -1500), near = Home + new Vector3(900, 60, 0);
        var intelligence = Knowledge(1, store =>
        {
            store.Observe(Own, new(3, 1), new(Other, 700), far, IntelligenceState.Detected, store.CurrentTick, isAir: true);
            store.Observe(Own, new(4, 1), new(Other, 700), near, IntelligenceState.Detected, store.CurrentTick, isAir: true);
        });
        Assert.Equal("AIR ATTACK / EAST", Assert.NotNull(new AirAttackTracker().Update(Session, Local, intelligence, Home, TicksPerSecond)).Label);
        Assert.Equal("AIR ATTACK", Assert.NotNull(new AirAttackTracker().Update(Session, Local, intelligence, null, TicksPerSecond)).Label);
    }

    [Fact]
    public void EveryKindOfAlertHasOnePlaceInTheList()
    {
        PlayerAlertState all = PlayerAlertState.None;
        for (int index = 0; index < AlertLifecycleTracker.Categories; index++) all |= AlertLifecycleTracker.Kind(index);
        var experience = default(PlayerExperienceSnapshot) with { Player = Local, Alerts = all };
        var kinds = Enumerable.Range(0, AlertLifecycleTracker.Categories).Select(index => ActionableAlertLayout.Ordered(experience, index).Kind).ToArray();
        Assert.Equal(AlertLifecycleTracker.Categories, kinds.Distinct().Count());
        Assert.Equal(AlertLifecycleTracker.Categories, ResourcePowerHudModel.CountActiveAlerts(all));
        Assert.Contains(PlayerAlertState.AirAttack, kinds);
        Assert.Equal(HudAlertSeverity.Warning, ResourcePowerHudModel.ResolveAlertSeverity(PlayerAlertState.AirAttack));
    }

    private static readonly AxisAlignedBounds Bounds = new(Vector3.Zero, new(4096, 200, 4096));

    private static FactionIntelligenceSnapshot Seen(ulong tick, Vector3 position) => Knowledge(tick, store =>
        store.Observe(Own, new(3, 1), new(Other, 700), position, IntelligenceState.Detected, store.CurrentTick, isAir: true));

    private static FactionIntelligenceSnapshot Knowledge(ulong tick, Action<FactionIntelligenceStore> observe)
    {
        var store = new FactionIntelligenceStore();
        store.BeginTick(new(tick));
        observe(store);
        return store.Capture(Own, Bounds);
    }

    private static RenderInstance Flying(uint id, Vector3 position, PlayerId owner)
    {
        RenderInstance unit = Unit(id, position, owner);
        return unit with { UnitFeature = unit.UnitFeature with { IsAirborne = true } };
    }

    private static IEnumerable<RtsMinimapSymbol> Minimap(PresentationSnapshot snapshot) =>
        RtsMinimapModelBuilder.Build(snapshot, Bounds, Local).Symbols;

    private static RenderWorld World(RenderInstance[] instances, FactionIntelligenceSnapshot? intelligence = null)
    {
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(Snapshot(instances, intelligence));
        var world = new RenderWorld();
        world.Update(buffer);
        return world;
    }

    private sealed class Hill : ITerrainQuery
    {
        public static float Height(float x) => x * .01f;
        public AxisAlignedBounds WorldBounds => Bounds;
        public bool TrySampleHeight(float worldX, float worldZ, out float height) { height = Height(worldX); return true; }
        public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal) { normal = Vector3.UnitY; return true; }
    }
}
