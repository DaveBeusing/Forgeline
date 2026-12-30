using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class InfantryCoverInteractionTests
{
    [Fact]
    public void StatusSaysWhyASquadMovedAndWhetherItMayMove()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        EntityId squad = match.GetBase(new PlayerId(1)).StartingUnits.First(unit => entities.HasComponent<SuppressionProfile>(unit));
        var interaction = new PresentationInteractionState();
        interaction.SetSelection([squad]);
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        SelectedUnitOrderView Next()
        {
            match.Simulation.AdvanceOneTick();
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            return Assert.Single(snapshot.SelectedOrders!.Orders.ToArray());
        }

        Assert.Equal("IDLE", Next().Status);
        Vector3 start = entities.GetComponent<WorldTransform>(squad).Position, spot = start + new Vector3(20, 0, 0);
        SimulationTick now = match.Simulation.CurrentTick;
        entities.AddComponent(squad, new MovementOrder(new(1), spot, now, now));
        entities.AddComponent(squad, new CoverReaction(start, spot, CoverReactionStatus.Moving, now));
        SelectedUnitOrderView order = Next();
        Assert.Equal((SelectedUnitOrderKind.Move, "TAKING COVER", spot), (order.Kind, order.Status, order.Target));

        entities.SetComponent(squad, new CoverReaction(start, spot, CoverReactionStatus.InCover, now));
        TacticalStop(match, squad);
        entities.AddComponent(squad, new CoverReaction(start, spot, CoverReactionStatus.InCover, now));
        Assert.Equal("IDLE — TOOK COVER", Next().Status);

        entities.RemoveComponent<CoverReaction>(squad);
        entities.AddComponent(squad, new StayInPlace(now));
        Assert.Equal("IDLE — HOLDS EXACT POSITION", Next().Status);
    }

    [Fact]
    public void TheOrderLineOfAnAdvancingSquadShowsItsNextCover()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        // Two squads share a route from the start. A single one gets it when it meets an enemy.
        EntityId squad = match.GetBase(new PlayerId(1)).StartingUnits.First(entities.HasComponent<SuppressionProfile>);
        EntityId[] squads = [squad, match.UnitFactory.Create(match.Services.UnitDefinitions[UnitIds.RifleSquad], entities.GetComponent<WorldTransform>(squad).Position + new Vector3(0, 0, 6), new(1))];
        var interaction = new PresentationInteractionState();
        interaction.SetSelection([squad]);
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        Vector3 start = entities.GetComponent<WorldTransform>(squad).Position, spot = start + new Vector3(8, 0, 0), end = start + new Vector3(60, 0, 0);
        entities.AddComponent(squad, new AdvanceStyle(AdvanceBehaviour.Careful));
        match.Simulation.SubmitCommand(new AttackMoveCommand(new(1), squads, end, match.Simulation.CurrentTick), match.Simulation.CurrentTick.Next());
        match.Simulation.RunTicks(10, TestContext.Current.CancellationToken);
        SimulationTick now = match.Simulation.CurrentTick;
        entities.AddComponent(squad, new CoverAdvance(spot, start, CoverAdvanceStatus.Running, now, now, end, 0, now, now));
        match.Simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
        SelectedUnitOrderView order = Assert.Single(snapshot.SelectedOrders!.Orders.ToArray());
        Assert.Equal(spot, order.Stage);
        Assert.True(order.HasTarget);
        Assert.Equal("ATTACK MOVE — RUNNING TO COVER / CAREFUL", order.Status);
    }

    [Fact]
    public void DrawnPostureFollowsCoverAndSuppression()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        EntityId squad = match.GetBase(new PlayerId(1)).StartingUnits.First(entities.HasComponent<SuppressionProfile>);
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, new PresentationInteractionState());
        InfantryAction Next()
        {
            match.Simulation.AdvanceOneTick();
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            return Assert.Single(snapshot.Instances.ToArray(), instance => instance.Entity == squad).MechanicalPose.Infantry.Action;
        }
        InfantryAction Suppress(SuppressionLevel level, double value)
        {
            SimulationTick now = match.Simulation.CurrentTick;
            entities.SetComponent(squad, new SuppressionState(value, level, now, now));
            return Next();
        }

        Assert.Equal(InfantryAction.Idle, Next());
        Assert.Equal(InfantryAction.Pinned, Suppress(SuppressionLevel.Pinned, 1));
        Assert.Equal(InfantryAction.Suppression, Suppress(SuppressionLevel.Suppressed, .5));
        Assert.Equal(InfantryAction.Idle, Suppress(SuppressionLevel.Normal, 0));

        TacticalAreaDefinition cover = match.Battlefield.TacticalAreas.Areas.First(area => area.InfantryDamageMultiplier < 1);
        Vector3 spot = new((cover.Bounds.Minimum.X + cover.Bounds.Maximum.X) / 2, 0, (cover.Bounds.Minimum.Z + cover.Bounds.Maximum.Z) / 2);
        entities.SetComponent(squad, entities.GetComponent<WorldTransform>(squad) with { Position = spot });
        Next();
        Assert.Equal(InfantryAction.Cover, Next());
    }

    [Theory]
    [InlineData(12, PlayerActionRequestKind.UseCover)]
    [InlineData(13, PlayerActionRequestKind.StayInPlace)]
    [InlineData(17, PlayerActionRequestKind.AdvanceFast)]
    [InlineData(18, PlayerActionRequestKind.AdvanceBalanced)]
    [InlineData(19, PlayerActionRequestKind.AdvanceCareful)]
    public void OnlyInfantryOffersTheSetting(int item, PlayerActionRequestKind kind)
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        IReadOnlyList<EntityId> units = match.GetBase(new PlayerId(1)).StartingUnits;
        EntityId squad = units.First(entities.HasComponent<SuppressionProfile>);
        EntityId vehicle = units.First(unit => entities.HasComponent<ControllableEntity>(unit) && !entities.HasComponent<SuppressionProfile>(unit));
        var interaction = new PresentationInteractionState();
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        PlayerActionSnapshot Select(params EntityId[] selection)
        {
            interaction.SetSelection(selection);
            match.Simulation.AdvanceOneTick();
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            return snapshot.PlayerActions!;
        }

        PlayerActionSnapshot mixed = Select(squad, vehicle);
        Assert.Equal(1, mixed.Tactical!.EligibleCount(item));
        Assert.True(PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, item, mixed).CanActivate);
        PlayerActionRequest request = item < 17 ? PlayerActionRequest.SetCoverUse([squad], kind == PlayerActionRequestKind.UseCover)
            : PlayerActionRequest.SetAdvance([squad], item switch { 17 => AdvanceBehaviour.Fast, 18 => AdvanceBehaviour.Balanced, _ => AdvanceBehaviour.Careful });
        Assert.Equal(kind, request.Kind);

        PlayerActionDockItemState state = PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, item, Select(vehicle));
        Assert.False(state.CanActivate);
    }

    [Theory]
    [InlineData(20, PlayerActionRequestKind.SmokeWhenAimedAt)]
    [InlineData(21, PlayerActionRequestKind.SmokeOnOrder)]
    public void OnlyVehiclesWithChargesOfferSmokeByItself(int item, PlayerActionRequestKind kind)
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        IReadOnlyList<EntityId> units = match.GetBase(new PlayerId(1)).StartingUnits;
        EntityId squad = units.First(entities.HasComponent<SuppressionProfile>), vehicle = match.UnitFactory.Create(match.Services.UnitDefinitions[UnitIds.MainBattleTank], entities.GetComponent<WorldTransform>(units[0]).Position + new Vector3(12, 0, 12), new(1));
        var interaction = new PresentationInteractionState();
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        PlayerActionSnapshot Select(params EntityId[] selection)
        {
            interaction.SetSelection(selection);
            match.Simulation.AdvanceOneTick();
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            return snapshot.PlayerActions!;
        }

        PlayerActionSnapshot mixed = Select(squad, vehicle);
        Assert.Equal(1, mixed.Tactical!.EligibleCount(item));
        Assert.True(PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, item, mixed).CanActivate);
        Assert.Equal(kind, PlayerActionRequest.SetAutomaticSmoke([vehicle], item == 20).Kind);
        Assert.False(PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, item, Select(squad)).CanActivate);
    }

    private static void TacticalStop(MatchRuntime match, EntityId squad)
    {
        match.Simulation.SubmitCommand(new MoveEntitiesCommand(new(1), [squad],
            match.Simulation.Entities.GetComponent<WorldTransform>(squad).Position, match.Simulation.CurrentTick), match.Simulation.CurrentTick.Next());
        match.Simulation.RunTicks(40, TestContext.Current.CancellationToken);
    }
}
