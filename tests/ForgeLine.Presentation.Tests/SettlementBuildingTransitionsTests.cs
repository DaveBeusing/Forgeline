using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class SettlementBuildingTransitionsTests
{
    [Fact]
    public void FallingSectionsHaveDistinctStablePresentationIdentitiesAcrossTicks()
    {
        var source = ChunkDecorationFixture.Settlement(new SettlementPlan(
            [new(SettlementCatalog.IndexOf("office"), 128000, 0, 128000, 0, 1000, 255)], [], [], [], [], null));
        var transitions = new SettlementBuildingTransitions();
        transitions.Prepare(Snapshot(source, 1, []), Vector3.Zero, true);
        KnownSettlementBuilding[] known = [new(0, SettlementBuildingStage.Rubble, 2, 2)];
        transitions.Prepare(Snapshot(source, 2, known), Vector3.Zero, true);
        RenderInstance[] before = transitions.CaptureCollapseParts();
        Assert.Equal(5, before.Length);
        Assert.Equal(before.Length, before.Select(part => part.Entity).Distinct().Count());
        Assert.All(before[..4], part => Assert.True(part.Decoration.HasTransformMotion));
        Assert.False(before[^1].Decoration.HasTransformMotion);
        transitions.Prepare(Snapshot(source, 26, known), Vector3.Zero, true);
        RenderInstance[] later = transitions.CaptureCollapseParts();
        Assert.Equal(before.Select(part => part.Entity), later.Select(part => part.Entity));
        Assert.NotEqual(before[0].Transform, later[0].Transform);
    }

    [Fact]
    public void AdmissionIsBoundedNearestFirstAndChangesWithTheCamera()
    {
        var source = Source();
        var transitions = new SettlementBuildingTransitions();
        transitions.Prepare(Snapshot(source, 1, []), Vector3.Zero, true);
        var changes = Enumerable.Range(0, 40).Select(index => new KnownSettlementBuilding(index, SettlementBuildingStage.Rubble, 2, 2)).ToArray();
        var current = Snapshot(source, 2, changes);
        transitions.Prepare(current, Vector3.Zero, true);
        Assert.Equal(16, transitions.Collapses.Length);
        Assert.Equal(Enumerable.Range(0, 16), transitions.Collapses.Select(value => value.ObjectIndex));
        transitions.Prepare(current, new(250, 0, 128), true);
        Assert.Equal(Enumerable.Range(24, 16).Reverse(), transitions.Collapses.Select(value => value.ObjectIndex));
        transitions.Prepare(current, new(110, 0, 128), true);
        Assert.Equal(20, transitions.Collapses[0].ObjectIndex);
        Assert.Contains(transitions.Collapses, value => value.ObjectIndex == 12);
        Assert.DoesNotContain(transitions.Collapses, value => value.ObjectIndex == 28);
        transitions.Prepare(current, Vector3.Zero, false);
        Assert.Empty(transitions.Collapses);
        Assert.Empty(transitions.Fires);
    }

    [Fact]
    public void OldDiscoveryFirstPublicationRewindAndObserverRecreationDoNotReplayEffects()
    {
        var source = Source();
        var known = new[] { new KnownSettlementBuilding(0, SettlementBuildingStage.Rubble, 2, 2),
            new KnownSettlementBuilding(1, SettlementBuildingStage.Ruined, 2, null) };
        var transitions = new SettlementBuildingTransitions();
        transitions.Prepare(Snapshot(source, 1, []), Vector3.Zero, true);
        transitions.Prepare(Snapshot(source, 2, known), Vector3.Zero, true);
        Assert.Single(transitions.Collapses); Assert.Empty(transitions.Fires);
        var recreated = new SettlementBuildingTransitions();
        recreated.Prepare(Snapshot(source, 3, known), Vector3.Zero, true);
        Assert.Empty(recreated.Collapses); Assert.Empty(recreated.Fires);
        transitions.Prepare(Snapshot(source, 1, known), Vector3.Zero, true);
        Assert.Empty(transitions.Collapses); Assert.Empty(transitions.Fires);
        transitions.Prepare(Snapshot(source, 2, known), Vector3.Zero, true);
        Assert.Single(transitions.Collapses);
    }

    [Fact]
    public void LosingSightStopsActiveEffectsAndReappearanceKeepsTheirOriginalAge()
    {
        var source = Source();
        var transitions = new SettlementBuildingTransitions();
        transitions.Prepare(Snapshot(source, 1, []), Vector3.Zero, true);
        var known = new[] { new KnownSettlementBuilding(0, SettlementBuildingStage.Rubble, 2, 2),
            new KnownSettlementBuilding(1, SettlementBuildingStage.Ruined, 2, 2) };
        transitions.Prepare(Snapshot(source, 2, known), Vector3.Zero, true);
        Assert.Single(transitions.Collapses); Assert.Single(transitions.Fires);
        transitions.Prepare(Snapshot(source, 3, known, visible: false), Vector3.Zero, true);
        Assert.Empty(transitions.Collapses); Assert.Empty(transitions.Fires);
        Assert.Empty(transitions.CaptureParticleEffects(Snapshot(source, 3, known, visible: false)));
        Assert.Equal(2, transitions.Scorches.Length);
        var staleSight = new PresentationSnapshot(new(3), TimeSpan.FromMilliseconds(50), 0, [], Snapshot(source, 2, known).Intelligence)
            { ChunkDecorations = source, SettlementDamage = Snapshot(source, 3, known).SettlementDamage };
        transitions.Prepare(staleSight, Vector3.Zero, true);
        Assert.Empty(transitions.Collapses); Assert.Empty(transitions.Fires);
        var seenAgain = Snapshot(source, 12, known);
        transitions.Prepare(seenAgain, Vector3.Zero, true);
        Assert.Equal(.5f, Assert.Single(transitions.Fires).AgeSeconds);
        Assert.All(transitions.CaptureParticleEffects(seenAgain), effect => Assert.Equal(2UL, effect.VfxFeature.SpawnedAtTick));
        transitions.Prepare(Snapshot(source, 362, known), Vector3.Zero, true);
        Assert.Empty(transitions.Collapses); Assert.Empty(transitions.Fires);
    }

    [Fact]
    public void FiresEndAtCopiedAgeAndLargeSectionsDropInSequence()
    {
        var source = Source();
        var transitions = new SettlementBuildingTransitions();
        transitions.Prepare(Snapshot(source, 1, []), Vector3.Zero, true);
        var known = Enumerable.Range(0, 40).Select(index => new KnownSettlementBuilding(index, SettlementBuildingStage.Ruined, 2, 2)).ToArray();
        transitions.Prepare(Snapshot(source, 2, known), Vector3.Zero, true);
        Assert.Equal(8, transitions.Fires.Length);
        transitions.Prepare(Snapshot(source, 362, known), Vector3.Zero, true);
        Assert.Empty(transitions.Fires);
        var pose = new RenderTransform(new(128, 0, 128), Quaternion.Identity, new(32, 24, 20));
        Assert.True(SettlementBuildingTransitions.SectionPose(pose, 0, 4, .4f).Position.Y < 0);
        Assert.Equal(pose, SettlementBuildingTransitions.SectionPose(pose, 3, 4, .4f));
        Assert.True(SettlementBuildingTransitions.SectionPose(pose, 3, 4, 3.2f).Position.Y < -24);
    }

    private static ChunkDecorationSnapshot Source() => ChunkDecorationFixture.Settlement(new SettlementPlan(
        Enumerable.Range(0, 40).Select(index => new SettlementObject(SettlementCatalog.IndexOf("house_cottage"),
            10000 + index * 5000, 0, 128000, 0, 1000, 255)).ToArray(), [], [], [], [], null));
    private static PresentationSnapshot Snapshot(ChunkDecorationSnapshot source, ulong tick, KnownSettlementBuilding[] buildings, bool visible = true)
    {
        var sight = new FactionIntelligenceStore();
        sight.BeginTick(new(tick));
        if (visible) sight.MarkVisibleCircle(new(1), new(128, 0, 128), 300);
        return new(new(tick), TimeSpan.FromMilliseconds(50), 0, [], sight.Capture(new(1))) { ChunkDecorations = source,
            SettlementDamage = new(new FactionId(1), Array.AsReadOnly(buildings), [], tick) };
    }
}
