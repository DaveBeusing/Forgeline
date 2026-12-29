using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class SettlementBuildingKnowledgeTests
{
    private static readonly FactionId Blue = new(1), Red = new(2);

    [Fact]
    public void HiddenDamageRetainsTheLastKnownConditionAndDiscoveryDoesNotPublishAnUnseenAge()
    {
        var (state, sight, knowledge) = Create();
        state.BeginDamageTick(new(1)); state.ApplyDamage(0, 1);
        knowledge.Execute(Context(1));
        Assert.Equal(SettlementBuildingStage.Intact, knowledge.Capture(Blue).Get(0).Stage);
        Assert.False(knowledge.HasKnownChanges);
        See(sight, 2, Blue); knowledge.Execute(Context(2));
        var original = knowledge.Capture(Blue);
        Assert.Equal(new KnownSettlementBuilding(0, SettlementBuildingStage.Damaged, 2, null), original.Get(0));
        sight.BeginTick(new(3)); state.BeginDamageTick(new(3)); state.ApplyDamage(0, int.MaxValue);
        knowledge.Execute(Context(3));
        Assert.Same(original, knowledge.Capture(Blue));
        Assert.Equal(SettlementBuildingStage.Intact, knowledge.Capture(Red).Get(0).Stage);
        See(sight, 4, Blue, Red); knowledge.Execute(Context(4));
        Assert.Equal(new KnownSettlementBuilding(0, SettlementBuildingStage.Rubble, 4, null), knowledge.Capture(Blue).Get(0));
        Assert.Equal(new KnownSettlementBuilding(0, SettlementBuildingStage.Rubble, 4, null), knowledge.Capture(Red).Get(0));
        Assert.Equal(SettlementBuildingStage.Damaged, original.Get(0).Stage);
        Assert.NotSame(original, knowledge.Capture(Blue));
    }

    [Fact]
    public void OnlyAnObservedStageTransitionChangesTheChunkAndItsFiniteEffectAge()
    {
        var (state, sight, knowledge) = Create();
        See(sight, 10, Blue); state.BeginDamageTick(new(10)); state.ApplyDamage(0, 1);
        knowledge.Execute(Context(10));
        var damaged = knowledge.Capture(Blue);
        Assert.Equal(10ul, damaged.Get(0).WitnessedAtTick);
        Assert.Equal(1ul, damaged.ChunkRevision(new(4, 4)));
        See(sight, 11, Blue); state.BeginDamageTick(new(11)); state.ApplyDamage(0, 1);
        knowledge.Execute(Context(11));
        Assert.Same(damaged, knowledge.Capture(Blue));
        Assert.Equal(10ul, state.StageChangedAtTick(0));
        See(sight, 12, Blue); state.BeginDamageTick(new(12));
        state.ApplyDamage(0, state.GetCondition(0).Health - state.GetCondition(0).MaximumHealth / 4);
        knowledge.Execute(Context(12));
        var ruined = knowledge.Capture(Blue);
        Assert.Equal(SettlementBuildingStage.Ruined, ruined.Get(0).Stage);
        Assert.Equal(12ul, ruined.Get(0).WitnessedAtTick);
        Assert.Equal(2ul, ruined.ChunkRevision(new(4, 4)));
        Assert.Equal(SettlementBuildingStage.Damaged, damaged.Get(0).Stage);
        Assert.Throws<NotSupportedException>(() => ((IList<KnownSettlementBuilding>)ruined.Buildings)[0] = default);
        knowledge.Execute(Context(12)); Assert.Same(ruined, knowledge.Capture(Blue));
    }

    [Fact]
    public void AHiddenInteriorVisibilityCellPreventsPublishingTheWholeBuilding()
    {
        var (state, sight, knowledge) = Create(4);
        var bounds = state.Buildings[0].Bounds;
        var first = sight.WorldToCell(bounds.Minimum);
        var last = sight.WorldToCell(bounds.Maximum - new Vector3(.001f, 0, .001f));
        var gap = new VisibilityCellCoordinate(first.X + 3, first.Z + 3);
        sight.BeginTick(new(1));
        for (int z = first.Z; z <= last.Z; z++) for (int x = first.X; x <= last.X; x++)
            if (new VisibilityCellCoordinate(x, z) != gap) sight.MarkVisibleCircle(Blue, sight.CellCenter(new(x, z)), .01f);
        state.BeginDamageTick(new(1)); state.ApplyDamage(0, int.MaxValue); knowledge.Execute(Context(1));
        Assert.Empty(knowledge.Capture(Blue).Buildings);
        sight.MarkVisibleCircle(Blue, sight.CellCenter(gap), .01f); knowledge.Execute(Context(2));
        Assert.Equal(SettlementBuildingStage.Rubble, knowledge.Capture(Blue).Get(0).Stage);
        Assert.Null(knowledge.Capture(Blue).Get(0).WitnessedAtTick);
        Assert.Empty(knowledge.Capture(Red).Buildings);
    }

    private static (SettlementBuildingState State, FactionIntelligenceStore Sight, SettlementBuildingKnowledge Knowledge) Create(float cellSize = 32)
    {
        var original = ScenarioRegistry.Default.Resolve(CentralDivideScenario.CompositionKey).Battlefield;
        var footprint = new AxisAlignedBounds(new(1104, -1, 1104), new(1168, 10, 1168));
        var plan = new SettlementPlan([new(SettlementCatalog.IndexOf("house_cottage"), 1136000, 0, 1136000, 0, 1000, 255)],
            [], [], [], [footprint], null);
        var map = new BattlefieldDefinition(original.Metadata, original.Starts.ToArray(), original.Resources.ToArray(), original.WorldObjects.ToArray(),
            original.Sites.ToArray(), original.RoadNodes.ToArray(), original.RoadEdges.ToArray(), original.Crossings.ToArray(), original.Objectives.ToArray(),
            [.. original.StaticNavigationObstacles, footprint], original.TerrainVisual) { Settlement = plan };
        var state = new SettlementBuildingState(map);
        var sight = new FactionIntelligenceStore(new IntelligenceGridSettings { CellSizeMeters = cellSize });
        return (state, sight, new(state, plan, sight, [Blue, Red]));
    }

    private static void See(FactionIntelligenceStore sight, ulong tick, params FactionId[] factions)
    {
        sight.BeginTick(new(tick));
        foreach (var faction in factions) sight.MarkVisibleCircle(faction, new(1136, 0, 1136), 100);
    }

    private static SimulationContext Context(ulong tick) =>
        SimulationContext.ForObservation(new EntityRegistry(), new(tick), TimeSpan.FromMilliseconds(50));
}
