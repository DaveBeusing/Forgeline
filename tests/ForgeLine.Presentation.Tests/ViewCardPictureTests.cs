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

/// <summary>A card has to look like the mesh that it replaces, from wherever the camera looks.</summary>
[Collection("Native scene output")]
public sealed class ViewCardPictureTests
{
    private const int Width = 480, Height = RtsVisualReference.Height, Crop = 160;

    [Theory]
    [InlineData("mesh.world.forest.oak_a", 12, 58, .72, 14)]
    [InlineData("mesh.world.forest.spruce_b", 14, 58, .68, 22)]
    [InlineData("mesh.world.settlement.house_village", 12.15, 0, .72, 26)]
    [InlineData("mesh.world.settlement.apartment_mid", 18.5, 0, .78, 32)]
    public void ACardShowsTheSameAsTheMeshFromEveryDirection(string asset, float height, float limit, float overlap, float difference)
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE View Cards", 480, 360));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        graphics.Resize(Width, Height); // more than a small screen could show
        graphics.RenderFrame(GraphicsColor.ForgeLineClear, static _ => { });
        graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Low));
        RuntimeAssetCatalog catalog = CardSelectionTests.Assets.Value;
        using var renderer = new SimpleInstanceRenderer(graphics, catalog) { ScenerySelectsOnCard = false };
        bool forest = limit > 0;
        // The limits of the items lie far apart. At the same size, one of these shows its mesh and the other one its card.
        ulong mesh = Enumerable.Range(1, 10_000).Select(static id => (ulong)id).First(static id => SceneryDetail.Shift(id) < .77f), card = Enumerable.Range(1, 10_000).Select(static id => (ulong)id).First(static id => SceneryDetail.Shift(id) > 1.23f);
        RenderInstance sample = Item(mesh);
        if (!forest) limit = sample.Transform.Scale.Length() * .9f;
        byte[] empty = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, static _ => { });
        var strip = new byte[Crop * Crop * 4 * 2 * 6];
        var report = new List<string>();
        bool close = true;
        for (int view = 0; view < 6; view++)
        {
            float yaw = view * 1.13f, pitch = new[] { .45f, .75f, 1.05f, 1.35f, .6f, .9f }[view];
            var camera = new RtsCamera(new() { InitialTarget = new(0, height * .4f, 0), InitialDistance = 100, MinimumDistance = 1, MaximumDistance = 4000, InitialYawRadians = yaw, InitialPitchRadians = -pitch, VerticalFieldOfViewRadians = .6f });
            SetDiameter(camera, sample, limit);
            byte[] solid = Draw(camera, Item(mesh), 2), flat = Draw(camera, Item(card), 3);
            int both = 0, any = 0;
            Vector3 left = default, right = default;
            int leftCount = 0, rightCount = 0;
            for (int pixel = 0; pixel < Width * Height; pixel++)
            {
                bool a = !solid.AsSpan(pixel * 4, 4).SequenceEqual(empty.AsSpan(pixel * 4, 4)), b = !flat.AsSpan(pixel * 4, 4).SequenceEqual(empty.AsSpan(pixel * 4, 4));
                if (a && b) both++;
                if (a || b) any++;
                if (a) { left += Color(solid, pixel); leftCount++; }
                if (b) { right += Color(flat, pixel); rightCount++; }
            }
            float shared = both / (float)Math.Max(any, 1), distance = Vector3.Distance(left / Math.Max(leftCount, 1), right / Math.Max(rightCount, 1));
            report.Add(FormattableString.Invariant($"yaw {yaw:F1} pitch {pitch:F2}: overlap {shared:F2}, pixels {leftCount} and {rightCount}, color {left / Math.Max(leftCount, 1):F0} and {right / Math.Max(rightCount, 1):F0}"));
            close &= shared >= overlap && distance <= difference;
            for (int y = 0; y < Crop; y++)
            {
                int from = ((Height - Crop) / 2 + y) * Width + (Width - Crop) / 2, to = (y * 12 + view * 2) * Crop;
                solid.AsSpan(from * 4, Crop * 4).CopyTo(strip.AsSpan(to * 4));
                flat.AsSpan(from * 4, Crop * 4).CopyTo(strip.AsSpan((to + Crop) * 4));
            }
        }
        string output = Path.Combine(AppContext.BaseDirectory, "view-cards");
        Directory.CreateDirectory(output);
        TerrainCaptureImage.WritePng(Path.Combine(output, asset + ".png"), Crop * 12, Crop, strip);
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join('\n', report));
        Assert.Equal(0, graphics.Diagnostics.Resources.TextureBindingFailureCount);
        Assert.True(close, string.Join('\n', report));

        RenderInstance Item(ulong id)
        {
            ForestModel? model = ForestCatalog.Find(asset);
            AssetBounds box = catalog.Get(AssetId.Parse(asset)).Bounds!.Value;
            Vector3 size = model is { } plant ? ForestPalette.Size(plant, height) : new(box.MaxX - box.MinX, box.MaxY - box.MinY, box.MaxZ - box.MinZ);
            return new(new((uint)id, 1), new(Vector3.Zero, Quaternion.Identity, size), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World,
                WorldFeature: forest ? new(WorldVisualId.VegetationBroadleaf, WorldPresentationKind.Vegetation, default, false) : new(WorldVisualId.PropCrate, WorldPresentationKind.Prop, default, false))
            { Decoration = new(id, asset, model is { } root ? ForestPalette.PivotHeight(root) : 0, 1) { IsSettlement = !forest } };
        }

        byte[] Draw(RtsCamera camera, RenderInstance item, int level)
        {
            var snapshots = new PresentationSnapshotBuffer();
            snapshots.Publish(new(new SimulationTick(1), TimeSpan.FromMilliseconds(50), 1, new[] { item }));
            var world = new RenderWorld();
            Assert.True(world.Update(snapshots));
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
            int indices = RuntimeMeshData.FromPayload(catalog.Read(AssetId.Parse(asset + "_lod" + level)).Payload).Indices.Count;
            Assert.Equal((level == 3 ? 6 : indices, 1), (indices, renderer.LastDiagnostics.RuntimeMeshInstances));
            return picture;
        }

        static Vector3 Color(byte[] picture, int pixel) => new(picture[pixel * 4], picture[pixel * 4 + 1], picture[pixel * 4 + 2]);

        static void SetDiameter(RtsCamera camera, in RenderInstance item, float pixels)
        {
            float low = 1, high = 4000;
            for (int step = 0; step < 32; step++)
            {
                float distance = (low + high) / 2;
                camera.ApplyState(camera.CaptureState() with { Distance = distance });
                if (ScreenSpaceLod.ProjectedDiameter(item.Transform.Position, PresentationBounds.ResolveLocalHalfExtents(item).Length(), camera.GetMatrices(Width, Height), Height) > pixels) low = distance;
                else high = distance;
            }
        }
    }
}
