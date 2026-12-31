using System.Numerics;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Graphics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

[Collection("Native scene output")]
public sealed class TerrainSurfaceDetailTests
{
    [Fact]
    public void InvalidDetailFailsBeforeNativeAllocation()
    {
        var valid = TerrainSurfaceDetailSettings.Default;
        valid.Validate();
        foreach (var invalid in new[] { valid with { MicroTileMeters = float.NaN }, valid with { MicroTileMeters = 0 },
            valid with { MicroColorStrength = .09f }, valid with { MicroNormalStrength = -1 },
            valid with { RockSlopeEnd = valid.RockSlopeStart }, valid with { RockSlopeStart = float.PositiveInfinity } })
            Assert.Throws<ArgumentOutOfRangeException>(() => invalid.Validate());
    }

    [Theory]
    [InlineData(120f, false)] [InlineData(420f, true)] [InlineData(1000f, false)]
    public void DetailKeepsTextureRootAndDrawBudgetsAcrossSceneModes(float distance, bool shadowed)
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Terrain Detail Test", 512, 320));
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window,
            new() { ForceSoftwareAdapter = true, EnableDebugLayer = false, EnableVSync = false });
        graphics.ConfigureSceneOutput(new(shadowed, 1.15f, true));
        graphics.ConfigureDirectionalShadows(new(shadowed ? DirectionalShadowQuality.Low : DirectionalShadowQuality.Disabled));
        if (shadowed) graphics.ConfigureAtmosphere(GraphicsAtmosphereSettings.Default with { Quality = AtmosphereQuality.Height });
        var terrain = DevelopmentTerrainFactory.CreateRepresentativeWorld(chunkRadius: 1);
        var camera = new RtsCamera(new() { InitialDistance = distance, MaximumDistance = 2000 });
        Assert.Equal(distance, camera.Distance);
        byte[] disabled = Capture(TerrainSurfaceDetailSettings.Disabled, out var before, out long baselineBytes);
        byte[] detailed = Capture(TerrainSurfaceDetailSettings.Default, out var after, out long detailBytes);
        Assert.Equal(detailed, Capture(TerrainSurfaceDetailSettings.Default, out _, out _));
        Assert.Equal(disabled, Capture(TerrainSurfaceDetailSettings.Disabled, out _, out _));
        Assert.Equal(before.DrawCalls, after.DrawCalls);
        Assert.Equal(before.TextureBindingsPerDraw, after.TextureBindingsPerDraw);
        Assert.Equal(0, after.TextureBindingsPerDraw);
        Assert.Equal(20, after.MaximumTextureSamplesPerPixel);
        Assert.InRange(after.RootSignatureDwords, 1, 64);
        Assert.Equal(shadowed ? 8 : 47, after.RootSignatureDwords);
        // Rows and wetness of nine chunks at most.
        Assert.InRange(detailBytes - baselineBytes, 0, 9 * 33 * 33 * 4);
        Assert.Equal(0, graphics.Diagnostics.Health.SubmissionFaultCount);
        graphics.Resize(640, 400);
        graphics.RenderFrame(GraphicsColor.ForgeLineClear);
        Assert.Equal(640 * 400 * 4, Capture(TerrainSurfaceDetailSettings.Default, out _, out _).Length);

        byte[] Capture(TerrainSurfaceDetailSettings settings, out TerrainRenderDiagnostics diagnostics, out long bytes)
        {
            using var renderer = new TerrainRenderer(graphics, terrain, surfaceDetail: settings) { DebugChunksEnabled = false };
            renderer.Prepare(camera, graphics.Diagnostics.Surface.Width, graphics.Diagnostics.Surface.Height);
            byte[] pixels = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                if (shadowed)
                {
                    context.SetAtmosphereView(SceneAtmosphereSettings.CreateView(camera, context.Width, context.Height));
                    var frame = DirectionalShadowProjection.Create(camera.CaptureState(), SceneLightingSettings.Default, graphics.DirectionalShadows)[0];
                    context.BeginDirectionalShadowPass(frame);
                    renderer.RenderShadow(context, frame, 128);
                    context.EndDirectionalShadowPass();
                }
                renderer.Render(context, camera);
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            diagnostics = renderer.LastDiagnostics;
            bytes = graphics.Diagnostics.Resources.ResidentTextureBytes;
            return pixels;
        }
    }

    [Fact]
    public void StrategicPixelFootprintRemovesMicroDetailInsteadOfAliasing()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Terrain Minification Test", 256, 160));
        using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window,
            new() { ForceSoftwareAdapter = true, EnableDebugLayer = false, EnableVSync = false });
        var terrain = new TerrainWorld(new WorldGridSettings { ChunkSizeMeters = 2048, HeightSamplesPerSide = 2 },
            [new TerrainChunk(new(0, 0), new TerrainHeightfield(2, 2048, new float[4]))]);
        var settings = TerrainSurfaceDetailSettings.Default with { MicroTileMeters = 1 };
        // Both have detail, so the same instructions run. The software adapter still rounds in a different way on some processors, and
        // the noise of the ground makes a few pixels out of that. Detail that is still there changes a large part of the picture.
        using var detailed = new TerrainRenderer(graphics, terrain, surfaceDetail: settings) { DebugChunksEnabled = false };
        using var weaker = new TerrainRenderer(graphics, terrain, surfaceDetail: settings with
        {
            MicroColorStrength = settings.MicroColorStrength / 2, MicroNormalStrength = settings.MicroNormalStrength / 2
        }) { DebugChunksEnabled = false };
        for (int place = 0; place < 48; place++)
        {
            float share = ChangedShare(1000 + place * 9, place);
            Assert.True(share <= .002f, $"{share:P2} of place {place} differ.");
        }
        Assert.InRange(ChangedShare(20, 0), .02f, 1);

        // Share of the values that differ by more than the last step of rounding.
        float ChangedShare(float distance, int place)
        {
            byte[] first = Capture(weaker, distance, place), second = Capture(detailed, distance, place);
            Assert.Equal(first.Length, second.Length);
            int changed = first.Zip(second, static (a, b) => Math.Abs(a - b)).Count(static step => step > 1);
            return changed / (float)first.Length;
        }

        byte[] Capture(TerrainRenderer renderer, float distance, int place)
        {
            var camera = new RtsCamera(new() { InitialTarget = new(1024 + place * 7.3f, 0, 1024 - place * 3.1f), InitialDistance = distance, MaximumDistance = 2000 });
            return graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context => renderer.Render(context, camera));
        }
    }

    [Fact]
    public void SteepRockChangesProjectionWithTheExistingMaterialSamples()
    {
        string root = Path.Combine(Path.GetTempPath(), "forgeline-rock-projection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var records = new List<RuntimeAssetRecord>();
            byte[] stripes = new byte[8 * 8 * 4];
            for (int pixel = 0; pixel < 64; pixel++)
            {
                stripes[pixel * 4] = pixel % 8 < 4 ? (byte)200 : (byte)40;
                stripes[pixel * 4 + 1] = pixel % 8 < 4 ? (byte)40 : (byte)200;
                stripes[pixel * 4 + 2] = 80;
                stripes[pixel * 4 + 3] = 255;
            }
            var texture = new RuntimeTextureData(8, 8, RuntimeTextureFormat.Rgba8Unorm, RuntimeTextureColorSpace.Srgb,
                RuntimeTextureUsage.BaseColor, [new(8, 8, 32, stripes)]);
            Write("texture.test.rock", RuntimeAssetType.Texture, texture.ToPayload());
            var definitions = TerrainPresentationProfile.CreateCentralDivide().Materials;
            foreach (var material in definitions)
                Write(material.AssetId, RuntimeAssetType.Material, """{"baseColorTexture":"texture.test.rock"}"""u8.ToArray());
            File.WriteAllText(Path.Combine(root, RuntimeAssetCatalog.ManifestFileName), JsonSerializer.Serialize(
                new RuntimeAssetManifest { CompilerVersion = "test", Assets = records }, RuntimeAssetCatalog.CreateJsonOptions()));
            using var platform = new WindowsPlatform();
            using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Rock Projection Test", 320, 240));
            using var graphics = (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window,
                new() { ForceSoftwareAdapter = true, EnableDebugLayer = false, EnableVSync = false });
            var terrain = new TerrainWorld(new WorldGridSettings { HeightSamplesPerSide = 2 },
                [new TerrainChunk(new(0, 0), new TerrainHeightfield(2, 256, [0, 512, 0, 512]))]);
            var camera = new RtsCamera(new() { InitialTarget = new(128, 256, 128), InitialDistance = 120 });
            var profile = new TerrainPresentationProfile(definitions.Select(material => material with { TextureTileMeters = 32 }));
            var detail = TerrainSurfaceDetailSettings.Default with { MicroColorStrength = 0, MicroNormalStrength = 0 };
            byte[] before = Capture(detail with { Enabled = false });
            byte[] after = Capture(detail);
            Assert.NotEqual(before, after);
            Assert.Equal(after, Capture(detail));
            Assert.Equal(0, graphics.Diagnostics.Resources.TextureBindingFailureCount);

            byte[] Capture(TerrainSurfaceDetailSettings settings)
            {
                using var renderer = new TerrainRenderer(graphics, terrain, presentationProfile: profile,
                    runtimeAssets: RuntimeAssetCatalog.Load(root), surfaceDetail: settings) { DebugChunksEnabled = false };
                return graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context => renderer.Render(context, camera));
            }
            void Write(string id, RuntimeAssetType type, byte[] payload)
            {
                string file = id + ".flasset";
                RuntimeAssetFile.Write(Path.Combine(root, file), type, [], payload);
                records.Add(new() { Id = id, Type = type, SourcePath = file, RuntimePath = file, SourceHash = "test",
                    BuildHash = "test", RuntimeVersion = 1, CompilerVersion = "test" });
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
