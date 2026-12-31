using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.Tests.WorldSelection;
using ForgeLine.Presentation.Vehicles;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

/// <summary>A recorded flight, drawn with two neighbouring detail levels in the same moments.</summary>
[Collection("Native scene output")]
public sealed class HelicopterFlightNativeTests
{
    // A larger window is cut to a desktop of 1024 x 768, and the picture would have another size.
    private const int Width = 1000, Height = 740, Ticks = 100;
    private double _seconds;

    [Theory]
    [InlineData(440)]
    [InlineData(1250)]
    public void BodyAndRotorStayInPlaceWhenTheDetailLevelChanges(float distance)
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Flight", Width, Height));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        using var fine = new SimpleInstanceRenderer(graphics, CardSelectionTests.Assets.Value, lodDiameterScale: 1.25f);
        using var coarse = new SimpleInstanceRenderer(graphics, CardSelectionTests.Assets.Value, lodDiameterScale: .8f);
        TerrainWorld terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        Vector2 at = new(650, 520);
        var course = new HelicopterReferenceScene.Course(terrain, 1);
        double yaw = 0, height = 0;
        int compared = 0;
        for (int tick = 0; tick < Ticks; tick++)
        {
            // It takes off with a slow rotor, speeds up, turns to the left and brakes.
            double seconds = tick * .05, speed = seconds < 1 ? 0 : seconds < 3.5 ? Math.Min(18, (seconds - 1) * 8) : Math.Max(0, 18 - (seconds - 3.5) * 9);
            height = Math.Min(14, height + (seconds > .3 ? .3 : 0));
            if (seconds is > 2 and < 3.5) yaw += .4 * .05;
            at += new Vector2((float)Math.Sin(yaw), (float)Math.Cos(yaw)) * (float)(speed * .05);
            course.Advance((ulong)tick, at, (float)yaw, (float)height);
            if (tick % 20 != 15) continue;
            RenderInstance flying = course.Show(new PlayerId(1));
            var camera = new RtsCamera(new() { InitialTarget = flying.Transform.Position, InitialDistance = distance, MaximumDistance = 2000 });
            RenderWorld world = SoldierPosesTests.World(flying);
            Shape near = Draw(fine, camera, world), far = Draw(coarse, camera, world);
            Assert.True(far.Level > near.Level, $"Both have level {near.Level} at {distance} m.");
            Assert.InRange(Vector2.Distance(near.Middle, far.Middle), 0, .6f);
            Assert.InRange(Math.Abs(far.Pixels - near.Pixels), 0, Math.Max(3, near.Pixels * .07f));
            Assert.InRange((near.Low - far.Low).Length() + (near.High - far.High).Length(), 0, 4);
            compared++;
        }
        Assert.Equal(Ticks / 20, compared);

        Shape Draw(SimpleInstanceRenderer renderer, RtsCamera camera, RenderWorld world)
        {
            // The change to another level takes a moment. The last picture shows only the new one.
            byte[] picture = [];
            for (int i = 0; i < 3; i++)
            {
                double now = _seconds += 2;
                picture = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context => renderer.Render(context, camera, world, 1, now));
            }
            long x = 0, y = 0;
            int count = 0;
            Vector2 low = new(Width, Height), high = default;
            for (int i = 0; i < Width * Height; i++)
            {
                if (picture.AsSpan(i * 4, 3).SequenceEqual(picture.AsSpan(0, 3))) continue;
                (int column, int row) = (i % Width, i / Width);
                (x, y, count) = (x + column, y + row, count + 1);
                (low, high) = (Vector2.Min(low, new(column, row)), Vector2.Max(high, new(column, row)));
            }
            Assert.True(count > 5);
            InstanceRenderDiagnostics seen = renderer.LastDiagnostics;
            return new(new(x / (float)count, y / (float)count), low, high, count, seen.Lod2Instances > 0 ? 2 : seen.Lod1Instances > 0 ? 1 : 0);
        }
    }

    private readonly record struct Shape(Vector2 Middle, Vector2 Low, Vector2 High, int Pixels, int Level);
}
