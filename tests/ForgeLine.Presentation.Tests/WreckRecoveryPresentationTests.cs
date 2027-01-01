using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class WreckRecoveryPresentationTests
{
    private static readonly PlayerId Blue = new(1);

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    public void ARightClickOnAWreckLetsEngineersRecoverIt(bool engineer, bool squad, bool recovers)
    {
        var camera = new RtsCamera(new RtsCameraSettings { EdgeScrollEnabled = false, InitialTarget = Vector3.Zero, InitialDistance = 120 });
        EntityId wreck = new(9, 1);
        var instances = new List<RenderInstance>();
        if (engineer) instances.Add(Unit(new(5, 1), UnitIds.CombatEngineer));
        if (squad) instances.Add(Unit(new(6, 1), UnitIds.RifleSquad));
        var world = new RenderWorld();
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(new PresentationSnapshot(new(1), TimeSpan.FromMilliseconds(50), 1, [.. instances])
        { Wrecks = new([new(wreck, new(new(-2, 0, -4), new(2, 2, 4)), 42, 0, false)]) });
        Assert.True(world.Update(buffer));
        var controller = new RtsSelectionController(new SelectionFilter(Blue, ControllableEntityCategory.Unit));
        foreach (RenderInstance instance in instances) controller.Selection.Add(instance.Entity);
        var input = new InputState();
        ScreenProjection spot = camera.WorldToScreen(Vector3.Zero, 1600, 900);
        int x = (int)spot.Position.X, y = (int)spot.Position.Y;
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Right, x, y));
        controller.Update(input, camera, world, new SameTypeSelectionTests.FlatTerrain(), 1600, 900, 1);
        Assert.Equal(recovers, controller.HoveredWreck is not null);
        input.BeginFrame();
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonUp, PlatformMouseButton.Right, x, y));
        controller.Update(input, camera, world, new SameTypeSelectionTests.FlatTerrain(), 1600, 900, 1);
        Assert.True(controller.TryTakeMovementRequest(out MovementOrderRequest request));
        Assert.Equal(recovers ? new MoveShape { Recover = wreck } : null, request.Shape);
        Assert.True(request.Shape?.IsValid ?? true);

        static RenderInstance Unit(EntityId entity, UnitId unit) => new(entity, new RenderTransform(new(60, 0, entity.Index), Quaternion.Identity, Vector3.One), new RenderMeshHandle(1), RenderMaterialHandle.Default,
            RenderVisibilityMask.World, 1, new(Blue, ControllableEntityCategory.Unit, true), UnitFeature: new(unit, UnitPresentationDamageState.Intact, 0));
    }

    [Fact]
    public void OnlyVisibleWrecksWithSteelAreOffered()
    {
        var entities = new EntityRegistry();
        EntityId tank = Wreck(UnitIds.MainBattleTank), hidden = Wreck(UnitIds.MainBattleTank), falling = Wreck(UnitIds.TransportHelicopter);
        Wreck(UnitIds.RifleSquad);
        entities.AddComponent(falling, default(FallingWreck));
        EntityId engineer = entities.CreateEntity();
        entities.AddComponent(engineer, new RecoverWreckOrder(tank, default, default, Blue, default, default, default, Working: true));
        entities.AddComponent(tank, new WreckSalvage(WreckRecovery.RequiredTicks / 2, default));
        WreckView view = Assert.Single(WreckSnapshot.Capture(entities, DirectorateContent.CreateUnitCatalog(), Blue, entity => entity != hidden).Wrecks);
        Assert.Equal((tank, 42d, .5f, true), (view.Wreck, view.Steel, view.Progress, view.IsWorked));

        EntityId Wreck(UnitId unit)
        {
            EntityId wreck = entities.CreateEntity();
            entities.AddComponent(wreck, new WorldTransform(Vector3.Zero, Quaternion.Identity, new(3, 2, 6)));
            entities.AddComponent(wreck, new UnitWreckPresentationIdentity(unit, new(1)));
            return wreck;
        }
    }

    [Fact]
    public void TheTextsExistInBothLanguages()
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        try
        {
            var view = new WreckView(default, default, 42, .42f, true);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal(("RECOVER FOR 42 STEEL", "RECOVERY 42 %"), (WreckText.Offer(view), WreckText.Work(view)));
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal(("FUER 42 STAHL BERGEN", "BERGUNG 42 %"), (WreckText.Offer(view), WreckText.Work(view)));
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }
}
