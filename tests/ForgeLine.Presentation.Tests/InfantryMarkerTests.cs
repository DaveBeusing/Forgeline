using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;
using static ForgeLine.Presentation.Tests.RenderSubmission.SubmissionGraphics;

namespace ForgeLine.Presentation.Tests;

public sealed class InfantryMarkerTests
{
    private const int Width = 1920, Height = 1080;
    private static readonly PlayerId Local = new(1), Foreign = new(2);
    private static readonly Vector3 Center = new(2048, 0, 2048);
    private static readonly HudRect Clip = new(0, 60, Width, Height - 60);

    [Fact]
    public void LivingVisibleInfantryIsMarked()
    {
        RenderInstance hidden = Squad(6, 80, Foreign) with { Visibility = 0 };
        RenderInstance wreck = OverviewSymbolTests.Unit(7, Center - Vector3.UnitX * 80, Local, UnitIds.RifleSquad, UnitPresentationDamageState.Wreck);
        var markers = Update([Squad(1, 0, Local), Squad(2, 30, Foreign), Squad(3, -30, Local, UnitIds.CombatEngineer),
            OverviewSymbolTests.Unit(4, Center + Vector3.UnitZ * 40, Local), hidden, wreck], 420);
        Assert.Equal([(RtsUiIcon.SymbolInfantry, false), (RtsUiIcon.SymbolInfantry, true), (RtsUiIcon.SymbolEngineer, false)],
            markers.Select(m => (m.Icon, m.Enemy)));
        var camera = OverviewSymbolTests.Camera(420);
        Assert.All(markers.Zip([0, 30, -30]), pair => Assert.True(
            pair.First.Screen.Y < camera.WorldToScreen(Center + Vector3.UnitX * pair.Second, Width, Height).Position.Y));
    }

    [Fact]
    public void MarkersFadeInAboveCloseViewsAndGiveWayToOverviewSymbols()
    {
        foreach (var (distance, strength) in new[] { (60f, 0f), (90, 0), (125, .5f), (160, 1), (420, 1), (1000, 1), (1150, .5f), (1300, 0), (4000, 0) })
            Assert.Equal(strength, InfantryMarkers.Strength(OverviewSymbolTests.Camera(distance), enemy: false), 3);
        Assert.Empty(Update([Squad(1, 0, Local)], 60));
    }

    [Fact]
    public void EveryEnemyUnitIsMarkedAtAllTacticalDistances()
    {
        foreach (var (distance, strength) in new[] { (20f, 1f), (120, 1), (1000, 1), (1150, .5f), (1300, 0) })
            Assert.Equal(strength, InfantryMarkers.Strength(OverviewSymbolTests.Camera(distance), enemy: true), 3);
        RenderInstance[] units = [OverviewSymbolTests.Unit(1, Center, Local), OverviewSymbolTests.Unit(2, Center + Vector3.UnitX * 12, Foreign),
            Squad(3, 24, Foreign), OverviewSymbolTests.Unit(4, Center - Vector3.UnitX * 12, Foreign, UnitIds.MainBattleTank, UnitPresentationDamageState.Wreck)];
        // Both sides drive the same vehicles: a marked one is always hostile.
        foreach (float distance in new[] { 60f, 420 })
            Assert.Equal([true, true], Update(units, distance).Select(m => m.Enemy));
    }

    [Fact]
    public void SquadsOnOneSpotShareAMarkerButSidesNeverMix()
    {
        InfantryMarker[] markers = Update([Squad(1, 0, Local), Squad(2, .5f, Local), Squad(3, 1, Foreign)], 420, selected: [new(2, 1)]);
        Assert.Equal([(false, true), (true, false)], markers.Select(m => (m.Enemy, m.Selected)));
        Assert.Equal(InfantryMarkers.MaximumMarkers,
            Update([.. Enumerable.Range(0, 400).Select(i => Squad((uint)i + 1, i % 20 * 14 - 140, Local, z: i / 20 * 14 - 140))], 420).Length);
    }

    [Fact]
    public void AnEnemyInACrowdKeepsAtLeastADot()
    {
        InfantryMarker[] markers = Update([.. Enumerable.Range(0, 6).Select(i => OverviewSymbolTests.Unit((uint)i + 1,
            Center + Vector3.UnitX * (i * 9), Foreign))], 1000);
        Assert.Equal(6, markers.Length);
        Assert.InRange(markers.Count(m => m.Small), 2, 4);
        Assert.All(markers, m => Assert.True(m.Enemy));
        // Own squads are told apart by their missing red, so they need no dot.
        Assert.DoesNotContain(Update([Squad(1, 0, Local), Squad(2, 5, Local)], 1000), m => m.Small);
    }

    [Fact]
    public void TheUnitHighlightSettingLimitsMarkers()
    {
        RenderInstance[] squads = [Squad(1, 0, Local), Squad(2, 30, Local)];
        Assert.Equal(2, Update(squads, 420).Length);
        Assert.True(Assert.Single(Update(squads, 420, UnitHighlightMode.SelectedOnly, [new(2, 1)])).Selected);
        Assert.Empty(Update(squads, 420, UnitHighlightMode.Off, [new(2, 1)]));
    }

    [Fact]
    public void TheOverlayDrawsTheMarkers()
    {
        using var renderer = new RtsInformationOverlayRenderer(new FakeGraphicsDevice());
        var snapshot = OverviewSymbolTests.Snapshot([Squad(1, 0, Local), Squad(2, 30, Foreign)]);
        foreach (var (distance, expected) in new[] { (420f, 2), (60, 1), (5000, 0) })
        {
            renderer.Render(new FakeGraphicsCommandContext(), OverviewSymbolTests.Camera(distance), snapshot,
                new AxisAlignedBounds(Vector3.Zero, new(4096, 40, 4096)), RtsInformationLayerView.Empty, CombatGroupOverviewView.Empty, 96);
            Assert.Equal(expected, renderer.LastInfantryMarkers);
        }
    }

    private static InfantryMarker[] Update(RenderInstance[] instances, float distance,
        UnitHighlightMode mode = UnitHighlightMode.All, HashSet<EntityId>? selected = null)
    {
        var markers = new InfantryMarkers();
        markers.Update(OverviewSymbolTests.Snapshot(instances), OverviewSymbolTests.Camera(distance), Local, selected ?? [], mode, Clip, 1, Width, Height);
        return markers.Markers.ToArray();
    }

    private static RenderInstance Squad(uint id, float x, PlayerId owner, UnitId? unit = null, float z = 0) =>
        OverviewSymbolTests.Unit(id, Center + new Vector3(x, 0, z), owner, unit ?? UnitIds.RifleSquad);
}
