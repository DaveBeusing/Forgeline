using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.World;
using System.Numerics;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class MatchParticipantExtractionTests
{
    [Fact]
    public void CrossingMemoryChangesOnlyWhenSeenAndPublishedSnapshotsStayImmutable()
    {
        using MatchRuntime runtime = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay), TestContext.Current.CancellationToken);
        var entities = runtime.Simulation.Entities;
        EntityId bridge = runtime.BattlefieldRuntime.CrossingEntities["crossing.north_bridge"];
        var gateway = new PlayerCommandGateway(runtime.Simulation, runtime.Services.BuildingCommands, runtime.BattlefieldRuntime.MatchStateEntity);
        var buffer = new PresentationSnapshotBuffer();
        runtime.Simulation.RegisterTickObserver(new PresentationExtractor(buffer,
            new PresentationExtractionContext(runtime, new PlayerId(1), new PresentationInteractionState(), gateway)));
        EntityId sensor = entities.CreateEntity();
        var atBridge = entities.GetComponent<WorldTransform>(bridge);
        entities.AddComponent(sensor, atBridge);
        entities.AddComponent(sensor, new VisualSensorState(new FactionId(1), rangeMeters: 80));
        entities.SetComponent(bridge, new StrategicInfrastructureState(StrategicInfrastructureOperationalState.Disabled, 0));
        PresentationSnapshot seen = Capture();
        Assert.True(runtime.Intelligence.IsEntityCurrentlyIdentified(new FactionId(1), bridge));
        Assert.Equal(InfrastructurePresentationState.Disabled, Crossing(seen).InfrastructureFeature.State);
        entities.SetComponent(sensor, atBridge with { Position = new(-10000, 0, -10000) });
        entities.SetComponent(bridge, new StrategicInfrastructureState(StrategicInfrastructureOperationalState.Operational, 0));
        PresentationSnapshot hidden = Capture();
        Assert.False(runtime.Intelligence.IsEntityCurrentlyIdentified(new FactionId(1), bridge));
        Assert.Equal(InfrastructurePresentationState.Disabled, Crossing(hidden).InfrastructureFeature.State);
        Assert.Equal(SelectablePresentationMetadata.None, Crossing(hidden).Selectable);
        entities.SetComponent(sensor, atBridge);
        PresentationSnapshot reseen = Capture();
        Assert.Equal(InfrastructurePresentationState.Operational, Crossing(reseen).InfrastructureFeature.State);
        Assert.Equal(InfrastructurePresentationState.Disabled, Crossing(seen).InfrastructureFeature.State);
        Assert.Equal(InfrastructurePresentationState.Disabled, Crossing(hidden).InfrastructureFeature.State);
        Assert.Equal(runtime.Simulation.SessionId, reseen.SessionId);
        Assert.Equal(bridge, Crossing(reseen).Entity);
        PresentationSnapshot Capture() { runtime.Simulation.AdvanceOneTick(); Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot)); return snapshot; }
        RenderInstance Crossing(PresentationSnapshot snapshot) => Assert.Single(snapshot.Instances.ToArray(), item => item.Entity == bridge);
    }
    [Fact]
    public void ExtractionUsesConfiguredPlayerRatherThanPresetSideIds()
    {
        MatchComposition preset = CentralDivideScenario.CreateComposition();
        BattlefieldDefinition original = preset.Battlefield;
        var starts = original.Starts.Select((start, index) => start with
        {
            Player = new PlayerId(index == 0 ? 7UL : 11UL)
        }).ToArray();
        var map = new BattlefieldDefinition(original.Metadata with { Key = "test.remapped-starts" },
            starts, original.Resources.ToArray(), original.WorldObjects.ToArray(), original.Sites.ToArray(),
            original.RoadNodes.ToArray(), original.RoadEdges.ToArray(), original.Crossings.ToArray(),
            original.Objectives.Select((objective, index) => objective with { Owner = starts[index].Player }).ToArray(),
            original.StaticNavigationObstacles.ToArray(), original.TerrainVisual);
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay) with
        {
            Composition = preset with { Key = "test.remapped-starts.v1", Battlefield = map },
            Participants = starts.Select((start, index) => new MatchParticipantConfiguration(
                start.Player, new FactionId((uint)start.Player.Value), index, false)).ToArray()
        };
        using MatchRuntime runtime = MatchRuntime.Create(settings, TestContext.Current.CancellationToken);
        var gateway = new PlayerCommandGateway(runtime.Simulation, runtime.Services.BuildingCommands,
            runtime.BattlefieldRuntime.MatchStateEntity);
        var context = new PresentationExtractionContext(runtime, new PlayerId(11),
            new PresentationInteractionState(), gateway);
        Assert.Equal(runtime.GetBase(new PlayerId(11)), context.Side);
        var buffer = new PresentationSnapshotBuffer();
        runtime.Simulation.RegisterTickObserver(gateway);
        runtime.Simulation.RegisterTickObserver(new PresentationExtractor(buffer, context));
        runtime.Simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
        Assert.True(snapshot.PlayerExperience.HasValue);
        Assert.Equal(runtime.Simulation.SessionId, snapshot.SessionId);
    }

    [Fact]
    public void CrossingsAreDrawnUnseenButOnlyShowAStateThatThePlayerSaw()
    {
        using MatchRuntime runtime = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay),
            TestContext.Current.CancellationToken);
        var gateway = new PlayerCommandGateway(runtime.Simulation, runtime.Services.BuildingCommands,
            runtime.BattlefieldRuntime.MatchStateEntity);
        var buffer = new PresentationSnapshotBuffer();
        runtime.Simulation.RegisterTickObserver(new PresentationExtractor(buffer,
            new PresentationExtractionContext(runtime, new PlayerId(1), new PresentationInteractionState(), gateway)));
        EntityId bridge = runtime.BattlefieldRuntime.CrossingEntities["crossing.north_bridge"];
        Assert.False(runtime.Intelligence.IsEntityCurrentlyIdentified(new FactionId(1), bridge));

        foreach (var state in new[] { StrategicInfrastructureOperationalState.Operational, StrategicInfrastructureOperationalState.Disabled })
        {
            runtime.Simulation.Entities.SetComponent(bridge, new StrategicInfrastructureState(state, 0));
            runtime.Simulation.AdvanceOneTick();
            Assert.Equal(state, runtime.Simulation.Entities.GetComponent<StrategicInfrastructureState>(bridge).State);
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            RenderInstance drawn = Assert.Single(snapshot.Instances.ToArray(), item => item.Entity == bridge);
            Assert.Equal(new(InfrastructurePresentationKind.RoadBridge, InfrastructurePresentationState.Operational), drawn.InfrastructureFeature);
            Assert.Equal(SelectablePresentationMetadata.None, drawn.Selectable);
        }
    }
}
