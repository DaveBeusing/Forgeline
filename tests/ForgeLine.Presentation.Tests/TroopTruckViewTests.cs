using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class TroopTruckViewTests
{
    private const int BringTo = 32;
    private static readonly PlayerId Blue = new(1);

    [Fact]
    public void ButtonAndClickOnTheGroundSendTheSquadsWithATruckNearby()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = entities.GetComponent<WorldTransform>(match.GetBase(Blue).StartingUnits[0]).Position;
        EntityId squad = Unit(UnitIds.RifleSquad, new(0, 0, 30));
        var interaction = new PresentationInteractionState();
        interaction.SetSelection([squad]);
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        Assert.Equal((false, "NO FREE TRUCK NEARBY"), Button());
        EntityId truck = Unit(UnitIds.TroopTruck, new(0, 0, 50));
        Assert.True(Button().Enabled);

        var goal = new Vector3(home.X + 120, 0, home.Z + 60);
        Assert.True(match.Terrain.TrySampleHeight(goal.X, goal.Z, out goal.Y));
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
        var camera = new RtsCamera(new RtsCameraSettings { EdgeScrollEnabled = false, InitialTarget = goal, InitialDistance = 40 });
        Vector2 point = camera.WorldToScreen(goal, 1600, 900).Position;
        var targeting = new RtsTacticalTargetingController();
        targeting.Begin(PlayerActionRequest.BeginBringTargeting([squad]), snapshot.SessionId);
        Assert.Equal(TacticalTargetingMode.BringTo, targeting.Mode);
        var input = new InputState();
        input.Apply(PlatformInputEvent.PointerMoved((int)point.X, (int)point.Y));
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Left, (int)point.X, (int)point.Y));
        targeting.Update(input, camera, match.Terrain, snapshot, 1600, 900, FormationTemplate.Compact);
        Assert.True(targeting.TryTakeRequest(out PlayerActionRequest request));
        Assert.Equal(PlayerActionRequestKind.SubmitBring, request.Kind);
        Assert.InRange(Vector3.Distance(goal, request.TacticalWorldTarget), 0, 3);

        var gateway = new PlayerCommandGateway(match.Simulation, match.Services.BuildingCommands, match.BattlefieldRuntime.MatchStateEntity, 8,
            intelligence: match.Intelligence, weapons: match.Services.Weapons, artilleryWeapons: match.Services.ArtilleryWeapons);
        match.Simulation.RegisterTickObserver(gateway);
        Assert.True(PlayerActionRequestDispatcher.TryDispatch(request, Blue, gateway, match.Simulation.CurrentTick, out PlayerCommandSubmissionReceipt receipt));
        Assert.True(receipt.Accepted);
        match.Simulation.RunTicks(3, TestContext.Current.CancellationToken);
        Assert.Equal(truck, entities.GetComponent<BoardOrder>(squad).Vehicle);
        Assert.Equal(ShuttleStage.Loading, entities.GetComponent<ShuttleOrder>(truck).Stage);

        (bool Enabled, string? Reason) Button()
        {
            match.Simulation.AdvanceOneTick();
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot now));
            PlayerActionDockItemState state = PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, BringTo, now.PlayerActions);
            return (state.CanActivate, state.DisabledReason);
        }

        EntityId Unit(UnitId kind, Vector3 offset)
        {
            Vector3 place = home + offset;
            Assert.True(match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
            return match.UnitFactory.Create(match.Services.UnitDefinitions[kind], place, Blue);
        }
    }
}
