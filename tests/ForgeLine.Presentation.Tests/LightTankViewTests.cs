using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class LightTankViewTests
{
    private const int Hunt = 40;
    private static readonly PlayerId Blue = new(1);

    [Fact]
    public void ButtonAndClickOnTheGroundSendLightTanksHunting()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = entities.GetComponent<WorldTransform>(match.GetBase(Blue).StartingUnits[0]).Position;
        var gateway = new PlayerCommandGateway(match.Simulation, match.Services.BuildingCommands, match.BattlefieldRuntime.MatchStateEntity, 8,
            intelligence: match.Intelligence, weapons: match.Services.Weapons, artilleryWeapons: match.Services.ArtilleryWeapons);
        match.Simulation.RegisterTickObserver(gateway);
        EntityId tank = Unit(UnitIds.MainBattleTank, new(0, 0, 30)), light = Unit(UnitIds.LightTank, new(0, 0, 50));
        var interaction = new PresentationInteractionState();
        interaction.SetSelection([tank]);
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        Assert.Equal((false, "NO LIGHT TANK"), Button());
        interaction.SetSelection([tank, light]);
        Assert.True(Button().Enabled);

        var goal = new Vector3(home.X + 60, 0, home.Z + 60);
        Assert.True(match.Terrain.TrySampleHeight(goal.X, goal.Z, out goal.Y));
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
        var camera = new RtsCamera(new RtsCameraSettings { EdgeScrollEnabled = false, InitialTarget = goal, InitialDistance = 40 });
        Vector2 point = camera.WorldToScreen(goal, 1600, 900).Position;
        var targeting = new RtsTacticalTargetingController();
        targeting.Begin(PlayerActionRequest.BeginHuntTargeting([tank, light]), snapshot.SessionId);
        Assert.Equal(TacticalTargetingMode.Hunt, targeting.Mode);
        var input = new InputState();
        input.Apply(PlatformInputEvent.PointerMoved((int)point.X, (int)point.Y));
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Left, (int)point.X, (int)point.Y));
        targeting.Update(input, camera, match.Terrain, snapshot, 1600, 900, FormationTemplate.Compact);
        Assert.True(targeting.TryTakeRequest(out PlayerActionRequest request));
        Assert.Equal(PlayerActionRequestKind.SubmitHunt, request.Kind);
        Assert.InRange(Vector3.Distance(goal, request.TacticalWorldTarget), 0, 3);

        Assert.True(PlayerActionRequestDispatcher.TryDispatch(request, Blue, gateway, match.Simulation.CurrentTick, out PlayerCommandSubmissionReceipt receipt));
        Assert.True(receipt.Accepted);
        interaction.SetSelection([light]);
        match.Simulation.RunTicks(3, TestContext.Current.CancellationToken);
        Assert.Equal(request.TacticalWorldTarget, entities.GetComponent<HuntOrder>(light).Area);
        Assert.False(entities.HasComponent<HuntOrder>(tank));
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot after));
        SelectedUnitOrderView shown = Assert.Single(after.SelectedOrders!.Orders.ToArray());
        Assert.Equal(SelectedUnitOrderKind.Hunt, shown.Kind);
        Assert.StartsWith("HUNT", shown.Status, StringComparison.Ordinal);

        (bool Enabled, string? Reason) Button()
        {
            match.Simulation.AdvanceOneTick();
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot now));
            PlayerActionDockItemState state = PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, Hunt, now.PlayerActions);
            return (state.CanActivate, state.DisabledReason);
        }

        EntityId Unit(UnitId kind, Vector3 offset)
        {
            Vector3 place = home + offset;
            Assert.True(match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
            return match.UnitFactory.Create(match.Services.UnitDefinitions[kind], place, Blue);
        }
    }

    [Fact]
    public void ItsGunLooksLikeTheGunOfABattleTank()
    {
        WeaponId light = DirectorateContent.WeaponIds.LightCannon, heavy = DirectorateContent.WeaponIds.MainBattleCannon;
        Assert.Equal(VfxPresentationCatalog.ResolveMuzzle(heavy), VfxPresentationCatalog.ResolveMuzzle(light));
        Assert.Equal(VfxPresentationCatalog.ResolveProjectile(heavy), VfxPresentationCatalog.ResolveProjectile(light));
        Assert.Equal(VfxPresentationCatalog.ResolveImpact(heavy, TargetClass.Structure), VfxPresentationCatalog.ResolveImpact(light, TargetClass.Structure));
        Assert.Equal(VfxPresentationCatalog.ResolveImpactExplosion(heavy), VfxPresentationCatalog.ResolveImpactExplosion(light));
    }
}
