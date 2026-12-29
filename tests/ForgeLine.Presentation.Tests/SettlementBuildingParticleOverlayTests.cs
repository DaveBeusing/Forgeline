using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class SettlementBuildingParticleOverlayTests
{
    [Fact]
    public void OverlaySharesOriginalImmutablePagesAndClockWithoutMutatingTheirInstances()
    {
        var first = new RenderInstance(new(1, 1), new(Vector3.One, Quaternion.Identity, Vector3.One), new(1),
            RenderMaterialHandle.Default, RenderVisibilityMask.World);
        var original = RenderInstanceList.From(new[] { first, first with { Entity = new(2, 1) } });
        original = new(original.Sections.ToArray(), 12.5);
        var extra = first with { Entity = new(0xDB000000, 1), VfxFeature = new(VfxEffectKind.DestructionDustCloud) };
        var overlay = RenderInstanceList.WithOverlay(original, new[] { extra });
        Assert.Equal(2, original.Length); Assert.Equal(3, overlay.Length);
        Assert.Same(original.Sections[0].Pages, overlay.Sections[0].Pages);
        Assert.Equal(12.5, overlay.ClockSeconds);
        Assert.Equal(original[0], overlay[0]); Assert.Equal(original[1], overlay[1]); Assert.Equal(extra, overlay[2]);
        Assert.Same(original, RenderInstanceList.WithOverlay(original, []));
    }

    [Fact]
    public void TenWitnessedCollapsesAndFiresHaveBoundedExistingEffectsAndReducedLowWork()
    {
        var plan = new SettlementPlan(Enumerable.Range(0, 20).Select(index => new SettlementObject(
            SettlementCatalog.IndexOf("house_cottage"), 10000 + index * 10000, 0, 128000, 0, 1000, 255)).ToArray(), [], [], [], [], null);
        var source = ChunkDecorationFixture.Settlement(plan);
        var sight = new FactionIntelligenceStore(); sight.BeginTick(new(2)); sight.MarkVisibleCircle(new(1), new(128, 0, 128), 300);
        var transitions = new SettlementBuildingTransitions();
        transitions.Prepare(Snapshot(1, []), Vector3.Zero, true);
        var known = Enumerable.Range(0, 20).Select(index => new KnownSettlementBuilding(index,
            index < 10 ? SettlementBuildingStage.Rubble : SettlementBuildingStage.Ruined, 2, 2)).ToArray();
        var snapshot = Snapshot(2, known);
        transitions.Prepare(snapshot, Vector3.Zero, true);
        RenderInstance[] medium = transitions.CaptureParticleEffects(snapshot), low = transitions.CaptureParticleEffects(snapshot, reduced: true);
        Assert.Equal(10, transitions.Collapses.Length); Assert.Equal(8, transitions.Fires.Length);
        Assert.Equal(56, medium.Length); Assert.Equal(8, low.Length);
        Assert.InRange(medium.Length, 0, SettlementBuildingTransitions.MaximumParticleOverlays);
        Assert.All(medium, effect => Assert.True(effect.VfxFeature.Kind is VfxEffectKind.DestructionDustCloud or
            VfxEffectKind.DestructionPersistentFire or VfxEffectKind.DestructionSmokePlume));
        Assert.All(medium, effect => Assert.Equal(2UL, effect.VfxFeature.SpawnedAtTick));
        Assert.Equal(medium.Length, medium.Select(effect => (effect.Entity, effect.VfxFeature.Kind)).Distinct().Count());

        PresentationSnapshot Snapshot(ulong tick, KnownSettlementBuilding[] buildings) =>
            new(new(tick), TimeSpan.FromMilliseconds(50), 0, [], sight.Capture(new(1))) { ChunkDecorations = source,
                SettlementDamage = new(new(1), Array.AsReadOnly(buildings), [], tick) };
    }
}
