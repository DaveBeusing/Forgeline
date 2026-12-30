using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class ProtectInteractionTests
{
    private const int Protect = 26, AirOnly = 27, HoldForAir = 28;

    [Fact]
    public void ButtonAndClickOnAnOwnUnitGiveTheOrder()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        EntityId[] units = [.. match.GetBase(new PlayerId(1)).StartingUnits.Where(unit => entities.HasComponent<GroundMovement>(unit))];
        EntityId guard = units.First(entities.HasComponent<FirePolicyState>), other = units.Last(unit => unit != guard);
        var interaction = new PresentationInteractionState();
        interaction.SetSelection([guard]);
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        match.Simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
        Assert.True(PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, Protect, snapshot.PlayerActions).CanActivate);

        Assert.True(Click(guard, out _) is null);
        PlayerActionRequest request = Assert.NotNull(Click(other, out Vector3 place));
        Assert.Equal((PlayerActionRequestKind.SubmitProtect, other), (request.Kind, request.TacticalTarget));
        match.Simulation.SubmitCommand(new MoveEntitiesCommand(new PlayerId(1), request.TacticalEntities!, place, match.Simulation.CurrentTick,
            shape: new MoveShape { Protect = request.TacticalTarget }), match.Simulation.CurrentTick.Next());
        match.Simulation.RunTicks(2, TestContext.Current.CancellationToken);
        Assert.True(buffer.TryReadLatest(out snapshot));
        SelectedUnitOrderView order = Assert.Single(snapshot.SelectedOrders!.Orders.ToArray());
        Assert.Equal((SelectedUnitOrderKind.Protect, "PROTECT", other), (order.Kind, order.Status, order.TargetEntity));

        PlayerActionRequest? Click(EntityId unit, out Vector3 at)
        {
            at = entities.GetComponent<WorldTransform>(unit).Position;
            var camera = new RtsCamera(new RtsCameraSettings { EdgeScrollEnabled = false, InitialTarget = at, InitialDistance = 40 });
            Vector2 point = camera.WorldToScreen(at, 1600, 900).Position;
            var targeting = new RtsTacticalTargetingController();
            targeting.Begin(PlayerActionRequest.BeginProtectTargeting([guard]), snapshot.SessionId);
            var input = new InputState();
            input.Apply(PlatformInputEvent.PointerMoved((int)point.X, (int)point.Y));
            input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Left, (int)point.X, (int)point.Y));
            targeting.Update(input, camera, match.Terrain, snapshot, 1600, 900, FormationTemplate.Compact);
            return targeting.TryTakeRequest(out PlayerActionRequest taken) ? taken : null;
        }
    }

    [Theory]
    [InlineData(AirOnly)]
    [InlineData(HoldForAir)]
    public void AirDefenceSettingsNeedAWeaponThatReachesTheAir(int item)
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityId unit = match.GetBase(new PlayerId(1)).StartingUnits.First(match.Simulation.Entities.HasComponent<FirePolicyState>);
        var interaction = new PresentationInteractionState();
        interaction.SetSelection([unit]);
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        match.Simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
        PlayerActionDockItemState state = PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, item, snapshot.PlayerActions);
        Assert.False(state.CanActivate);
        Assert.Equal("NO AIR DEFENCE WEAPON", state.DisabledReason);
        Assert.False(GameplayBindingRegistry.HasTacticalAction(item));
    }

    [Fact]
    public void ProtectHasAKeyThatThePlayerCanSet()
    {
        Assert.Equal(GameplayAction.Protect, GameplayBindingRegistry.TacticalAction(Protect));
        Assert.Equal(PlatformKey.Unknown, GameplayBindingRegistry.Default.Key(GameplayAction.Protect));
        Assert.Equal(PlatformKey.N, new GameplayBindingRegistry(new GameplayBindings().With(GameplayAction.Protect, PlatformKey.N)).Key(GameplayAction.Protect));
    }
}
