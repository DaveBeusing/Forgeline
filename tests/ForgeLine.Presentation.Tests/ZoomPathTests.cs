using System.Globalization;
using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.Tests.WorldSelection;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

/// <summary>Zooms from the ground to the overview and compares every picture with the one before it.</summary>
[Collection("Native scene output")]
public sealed class ZoomPathTests
{
    private const int Width = 320, Height = 180;

    [Fact]
    public void NoPictureOfAZoomJumps()
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Zoom Path", Width, Height));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Low));
        RuntimeAssetCatalog catalog = CardSelectionTests.Assets.Value;
        using var renderer = new SimpleInstanceRenderer(graphics, catalog) { ScenerySelectsOnCard = false };
        RenderWorld world = Town(catalog);

        const float step = 1.05f;
        var distances = new List<float>();
        for (float distance = 50; distance < 1900; distance *= step) distances.Add(distance);
        var changes = new List<float>();
        byte[] before = [];
        foreach (float distance in distances)
        {
            byte[] picture = Draw(ChunkDecorationFixture.Camera(new(128, 0, 128), distance));
            if (before.Length > 0) changes.Add(Change(before, picture));
            before = picture;
        }

        // The zoom itself changes every picture a little. A jump of the detail would stand out from the pictures around it.
        var worst = (Ratio: 0f, Distance: 0f);
        for (int index = 0; index < changes.Count; index++)
        {
            float[] around = [.. changes.Skip(Math.Max(index - 6, 0)).Take(13).Order()];
            float ratio = changes[index] / Math.Max(around[around.Length / 2], .05f);
            if (ratio > worst.Ratio) worst = (ratio, distances[index + 1]);
        }
        string report = string.Create(CultureInfo.InvariantCulture, $"largest change {worst.Ratio:F2} times its surroundings at {worst.Distance:F0} m; ") +
            string.Join(", ", changes.Select((change, index) => string.Create(CultureInfo.InvariantCulture, $"{distances[index + 1]:F0} m: {change:F2}")));
        TestContext.Current.TestOutputHelper?.WriteLine(report);
        Assert.True(changes.Max() > 5, report);
        Assert.True(worst.Ratio < 1.25f, report);

        byte[] Draw(RtsCamera camera)
        {
            GraphicsDirectionalShadowFrame shadow = DirectionalShadowProjection.Create(camera, Width, Height, SceneLightingSettings.Default, graphics.DirectionalShadows)[0];
            renderer.Prepare(camera, world, new(Width, Height, 1, shadow, 1024, 0));
            byte[] picture = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                context.BeginPass(GraphicsFramePass.World);
                context.BeginDirectionalShadowPass(shadow);
                renderer.RenderShadow(context, camera, world, 1, shadow, 1024, 256, 0);
                context.EndDirectionalShadowPass();
                renderer.Render(context, camera, world, 1, 0);
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            renderer.Submit(); renderer.Retire();
            return picture;
        }
    }

    /// <summary>Houses with a wood around them.</summary>
    private static RenderWorld Town(RuntimeAssetCatalog catalog)
    {
        string[] houses = ["house_village", "house_row", "apartment_mid", "house_villa_c"];
        var town = new List<RenderInstance>();
        for (int place = 0; place < 49; place++)
        {
            string asset = "mesh.world.settlement." + houses[place % houses.Length];
            AssetBounds box = catalog.Get(AssetId.Parse(asset)).Bounds!.Value;
            ulong id = (ulong)place + 100_000;
            town.Add(new(new((uint)id, 1), new(new(40 + place % 7 * 30, 0, 40 + place / 7 * 30), Quaternion.CreateFromAxisAngle(Vector3.UnitY, place * .7f), new(box.MaxX - box.MinX, box.MaxY - box.MinY, box.MaxZ - box.MinZ)),
                new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World, WorldFeature: new(WorldVisualId.PropCrate, WorldPresentationKind.Prop, default, false))
            { Decoration = new(id, asset, 0, 1) { IsSettlement = true } });
        }
        var snapshots = new PresentationSnapshotBuffer();
        snapshots.Publish(new(new SimulationTick(1), TimeSpan.FromMilliseconds(50), 1, town.ToArray()) { ChunkDecorations = new(ChunkDecorationFixture.Mixed()) });
        var world = new RenderWorld();
        Assert.True(world.Update(snapshots));
        return world;
    }

    private static float Change(byte[] left, byte[] right)
    {
        long sum = 0;
        for (int index = 0; index < left.Length; index++) sum += Math.Abs(left[index] - right[index]);
        return sum / (float)(left.Length / 4 * 3);
    }
}
