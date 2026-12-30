using System.Globalization;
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

public sealed class TransportInteractionTests
{
    private static readonly PlayerId Blue = new(1);

    [Fact]
    public void TheRingLoadsAndUnloadsAndSquadsInsideAreNotDrawn()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = entities.GetComponent<WorldTransform>(match.GetBase(Blue).StartingUnits[0]).Position;
        EntityId vehicle = Unit(UnitIds.InfantryFightingVehicle, new(0, 0, 40)), squad = Unit(UnitIds.RifleSquad, new(0, 0, 25)), tank = Unit(UnitIds.MainBattleTank, new(20, 0, 40));
        var interaction = new PresentationInteractionState();
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        var gateway = new PlayerCommandGateway(match.Simulation, match.Services.BuildingCommands, match.BattlefieldRuntime.MatchStateEntity, 8,
            intelligence: match.Intelligence, weapons: match.Services.Weapons, artilleryWeapons: match.Services.ArtilleryWeapons);
        match.Simulation.RegisterTickObserver(gateway);

        Assert.Equal([true, false, false], Offers(squad));
        Assert.Equal([false, false, false], Offers(tank));
        Assert.Equal([false, false, false], Offers(vehicle));
        Assert.Equal([true, false, false], Offers(squad, vehicle));
        Dispatch(PlayerActionRequest.BoardVehicles([squad, vehicle]));
        PresentationSnapshot coming = Select(vehicle);
        Assert.Equal(TransportText.Places(0, 1, 2), coming.Transports.Summary);
        Assert.True(Item(coming, 23));
        for (int tick = 0; tick < 300 && !entities.HasComponent<Passenger>(squad); tick++) match.Simulation.AdvanceOneTick();
        PresentationSnapshot riding = Select(vehicle);
        Assert.Equal(TransportText.Places(1, 0, 2), riding.Transports.Summary);
        CarrierView carrier = Assert.Single(riding.Transports.Carriers);
        Assert.Equal((vehicle, 1, 0, 1), (carrier.Vehicle, carrier.Inside, carrier.Expected, carrier.Free));
        Assert.DoesNotContain(riding.Instances.ToArray(), instance => instance.Entity == squad);
        Assert.Equal([false, true, true], Offers(vehicle));

        Dispatch(PlayerActionRequest.Unload([vehicle], entities.GetComponent<WorldTransform>(vehicle).Position + new Vector3(0, 0, 20), FormationTemplate.Compact, underSmoke: true));
        for (int tick = 0; tick < 400 && entities.HasComponent<Passenger>(squad); tick++) match.Simulation.AdvanceOneTick();
        PresentationSnapshot outside = Select(vehicle);
        Assert.Contains(outside.Instances.ToArray(), instance => instance.Entity == squad);
        Assert.Equal(1, entities.GetComponent<SmokeLauncher>(vehicle).Charges);

        EntityId Unit(UnitId kind, Vector3 offset)
        {
            Vector3 place = home + offset;
            Assert.True(match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
            return match.UnitFactory.Create(match.Services.UnitDefinitions[kind], place, Blue);
        }
        PresentationSnapshot Select(params EntityId[] selection)
        {
            interaction.SetSelection(selection);
            match.Simulation.AdvanceOneTick();
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            return snapshot;
        }
        bool Item(PresentationSnapshot snapshot, int item) => PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, item, snapshot.PlayerActions).CanActivate;
        bool[] Offers(params EntityId[] selection)
        {
            PresentationSnapshot snapshot = Select(selection);
            return [Item(snapshot, 22), Item(snapshot, 23), Item(snapshot, 24)];
        }
        void Dispatch(PlayerActionRequest request)
        {
            Assert.True(PlayerActionRequestDispatcher.TryDispatch(request, Blue, gateway, match.Simulation.CurrentTick, out PlayerCommandSubmissionReceipt receipt));
            Assert.True(receipt.Accepted, receipt.Failure.ToString());
        }
    }

    [Theory]
    [InlineData(true, 1, true)]
    [InlineData(true, 2, false)]
    [InlineData(false, 0, false)]
    public void ARightClickOnTheOwnVehicleSendsInfantryAboard(bool infantry, int taken, bool boards)
    {
        var camera = new RtsCamera(new RtsCameraSettings { EdgeScrollEnabled = false, InitialTarget = Vector3.Zero, InitialDistance = 120 });
        EntityId unit = new(5, 1), vehicle = new(6, 1);
        var instance = new RenderInstance(unit, new RenderTransform(new(60, 0, 0), Quaternion.Identity, Vector3.One), new RenderMeshHandle(1), RenderMaterialHandle.Default, RenderVisibilityMask.World, 1,
            new(Blue, ControllableEntityCategory.Unit, true), UnitFeature: new(infantry ? UnitIds.RifleSquad : UnitIds.MainBattleTank, UnitPresentationDamageState.Intact, 0));
        var world = new RenderWorld();
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(new PresentationSnapshot(new(1), TimeSpan.FromMilliseconds(50), 1, [instance]) { Transports = new([new(vehicle, new(1, 0, 1), 3, taken, 0, 2, false)], "") });
        Assert.True(world.Update(buffer));
        var controller = new RtsSelectionController(new SelectionFilter(Blue, ControllableEntityCategory.Unit));
        controller.Selection.Add(unit);
        var input = new InputState();
        ScreenProjection spot = camera.WorldToScreen(Vector3.Zero, 1600, 900);
        int x = (int)spot.Position.X, y = (int)spot.Position.Y;
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Right, x, y));
        controller.Update(input, camera, world, new SameTypeSelectionTests.FlatTerrain(), 1600, 900, 1);
        Assert.Equal(boards, controller.HoveredCarrier.HasValue);
        input.BeginFrame();
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonUp, PlatformMouseButton.Right, x, y));
        controller.Update(input, camera, world, new SameTypeSelectionTests.FlatTerrain(), 1600, 900, 1);
        Assert.True(controller.TryTakeMovementRequest(out MovementOrderRequest request));
        Assert.Equal(boards ? new MoveShape { Transport = TransportOrder.Board, Vehicle = vehicle } : null, request.Shape);
    }

    [Theory]
    [InlineData("en", "SQUADS 1/2, 1 ON THE WAY", "BOARD 1/2", "FULL 2/2")]
    [InlineData("de", "TRUPPS 1/2, 1 UNTERWEGS", "EINSTEIGEN 1/2", "VOLL 2/2")]
    public void PlacesAreReadInBothLanguages(string language, string coming, string offer, string full)
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            Assert.Equal((coming, offer, full), (TransportText.Places(1, 1, 2), TransportText.Offer(1, 2), TransportText.Offer(2, 2)));
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }
}
