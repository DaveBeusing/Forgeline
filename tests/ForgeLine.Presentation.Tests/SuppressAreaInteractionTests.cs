using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class SuppressAreaInteractionTests
{
    private const int Item = 11;

    [Fact]
    public void ButtonAimAndClickOrderFireThatThePlayerSees()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        EntityId engineer = match.GetBase(new PlayerId(1)).StartingUnits.First(unit => IsUnit(entities, unit, UnitIds.CombatEngineer));
        var interaction = new PresentationInteractionState();
        interaction.SetSelection([engineer]);
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        match.Simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
        Assert.Equal(1, snapshot.PlayerActions!.Tactical!.EligibleCount(Item));
        Assert.True(PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, Item, snapshot.PlayerActions).CanActivate);

        Vector3 position = entities.GetComponent<WorldTransform>(engineer).Position;
        Vector3 wanted = ClearGround(match, engineer, position);
        var camera = new RtsCamera(new RtsCameraSettings { EdgeScrollEnabled = false, InitialTarget = wanted, InitialDistance = 100 });
        var targeting = new RtsTacticalTargetingController();
        targeting.Begin(PlayerActionRequest.BeginSuppressAreaTargeting([engineer]), snapshot.SessionId);
        var input = new InputState();
        input.Apply(PlatformInputEvent.PointerMoved(800, 450));
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Left, 800, 450));
        targeting.Update(input, camera, match.Terrain, snapshot, 1600, 900, FormationTemplate.Compact);

        Assert.True(targeting.TryTakeRequest(out PlayerActionRequest request));
        Assert.Equal(PlayerActionRequestKind.SubmitSuppressArea, request.Kind);
        Assert.InRange(Vector2.Distance(new(request.TacticalWorldTarget.X, request.TacticalWorldTarget.Z), new(wanted.X, wanted.Z)), 0, 2);
        match.Simulation.SubmitCommand(new SuppressAreaCommand(new PlayerId(1), request.TacticalEntities!, request.TacticalWorldTarget,
            match.Simulation.CurrentTick, match.Services.Weapons), match.Simulation.CurrentTick.Next());
        match.Simulation.RunTicks(3, TestContext.Current.CancellationToken);

        Assert.True(buffer.TryReadLatest(out snapshot));
        SelectedUnitOrderView order = Assert.Single(snapshot.SelectedOrders!.Orders.ToArray());
        Assert.Equal((SelectedUnitOrderKind.SuppressArea, "SUPPRESS AREA — ENGAGING"), (order.Kind, order.Status));
        RenderInstance instance = snapshot.Instances.ToArray().Single(candidate => candidate.Entity == engineer);
        WorldTransform source = entities.GetComponent<WorldTransform>(engineer);
        Vector3 aim = Vector3.Transform(request.TacticalWorldTarget - source.Position, Quaternion.Inverse(source.Rotation));
        Assert.Equal(MathF.Atan2(aim.X, aim.Z), instance.UnitFeature.AimYawRadians, precision: 4);

        var draw = new DebugDraw { Enabled = true };
        Assert.Equal(1, SuppressedAreaOverlay.DrawOrders(draw, match.Terrain, snapshot, [engineer]));
        Assert.All(draw.Lines.ToArray(), line => Assert.InRange(
            Vector2.Distance(new(line.Start.X, line.Start.Z), new(order.Target.X, order.Target.Z)),
            SuppressiveFire.AreaRadiusMeters - .05f, SuppressiveFire.AreaRadiusMeters + .05f));
        Assert.Equal("SUPPRESS 10 M", Assert.Single(draw.Labels).Text);
        Assert.Equal(0, SuppressedAreaOverlay.DrawOrders(draw, match.Terrain, snapshot, []));
    }

    [Fact]
    public void UnsuitableUnitsDisableTheButtonWithAReason()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityId other = match.GetBase(new PlayerId(1)).StartingUnits.First(unit =>
            match.Simulation.Entities.HasComponent<ControllableEntity>(unit) && !IsUnit(match.Simulation.Entities, unit, UnitIds.CombatEngineer) &&
            !IsUnit(match.Simulation.Entities, unit, UnitIds.RifleSquad) && !IsUnit(match.Simulation.Entities, unit, UnitIds.ScoutVehicle));
        var interaction = new PresentationInteractionState();
        interaction.SetSelection([other]);
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        match.Simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));

        PlayerActionDockItemState state = PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, Item, snapshot.PlayerActions);
        Assert.False(state.CanActivate);
        Assert.Equal("NO SUPPRESSIVE WEAPON", state.DisabledReason);
    }

    [Fact]
    public void OrderHasItsOwnUnassignedKeyAndTheEngagementSettingsHaveNone()
    {
        Assert.Equal(GameplayAction.SuppressArea, GameplayBindingRegistry.TacticalAction(Item));
        Assert.Equal(PlatformKey.Unknown, GameplayBindingRegistry.Default.Key(GameplayAction.SuppressArea));
        Assert.All(Enumerable.Range(8, 3), item => Assert.False(GameplayBindingRegistry.HasTacticalAction(item)));
    }

    private static bool IsUnit(EntityRegistry entities, EntityId entity, UnitId unit) =>
        entities.TryGetComponent(entity, out UnitIdentity identity) && identity.UnitId == unit;

    private static Vector3 ClearGround(MatchRuntime match, EntityId shooter, Vector3 position)
    {
        var fire = new TerrainLineOfFirePolicy(match.Terrain);
        for (int step = 0; step < 32; step++)
        {
            (float sin, float cos) = MathF.SinCos(step / 32f * MathF.Tau);
            Vector3 center = position + new Vector3(cos, 0, sin) * 45;
            if (match.Terrain.TrySampleHeight(center.X, center.Z, out center.Y) &&
                fire.HasLineOfFire(shooter, shooter, position, center + Vector3.UnitY * 1.5f)) return center;
        }
        throw new InvalidOperationException("No clear ground near the starting units.");
    }
}
