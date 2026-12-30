using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.Tests.WorldSelection;
using ForgeLine.Presentation.Vehicles;
using Xunit;
using static ForgeLine.Presentation.Tests.RenderSubmission.SubmissionGraphics;

namespace ForgeLine.Presentation.Tests;

[Collection("Native scene output")]
public sealed class VehicleFittingsNativeTests
{
    private const int Width = 480, Height = 320;

    [Theory]
    [InlineData("cargo_truck", 2)]
    [InlineData("supply_truck", 2)]
    [InlineData("scout_vehicle", 3)]
    public void FittingsAtRestNeedNoDrawOfTheirOwnAndLookTheSame(string name, int fittings)
    {
        UnitId unit = name switch { "cargo_truck" => UnitIds.CargoTruck, "supply_truck" => UnitIds.SupplyTruck, _ => UnitIds.ScoutVehicle };
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Vehicles", Width, Height));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        using var renderer = new SimpleInstanceRenderer(graphics, CardSelectionTests.Assets.Value);
        var camera = new RtsCamera(new() { InitialDistance = 26 });

        (byte[] moving, int movingDraws) = Capture(hatch: 0, separate: true);
        (byte[] joined, int joinedDraws) = Capture(hatch: 0, separate: false);
        (byte[] open, _) = Capture(hatch: 1, separate: true);
        (byte[] shut, _) = Capture(hatch: 1, separate: false);

        Assert.Equal(moving, joined);
        Assert.Equal(movingDraws - fittings, joinedDraws);
        Assert.NotEqual(moving, open);
        Assert.Equal(joined, shut);

        (byte[] Picture, int Draws) Capture(float hatch, bool separate)
        {
            renderer.MovingFittings = separate;
            VehicleBody body = VehicleBody.AtRest(default, 0) with { Hatch = hatch };
            var instance = new RenderInstance(new EntityId(1, 1), new(camera.Target, Quaternion.Identity, DirectorateContent.CreateUnitCatalog()[unit].VisualScale), new(1),
                RenderMaterialHandle.Default, RenderVisibilityMask.World, 1)
            {
                Selectable = new(new PlayerId(1), ControllableEntityCategory.Unit),
                UnitFeature = new(unit, UnitPresentationDamageState.Intact),
                MechanicalPose = new(true, 0, 0, 0, 1, 0, 0) { Vehicle = new(body) }
            };
            RenderWorld world = SoldierPosesTests.World(instance);
            byte[] picture = [];
            for (int i = 0; i < 3; i++)
                picture = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context => renderer.Render(context, camera, world, 1));
            return (picture, renderer.LastDiagnostics.DrawCalls);
        }
    }
}
