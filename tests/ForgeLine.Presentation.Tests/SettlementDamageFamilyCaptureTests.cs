using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Presentation.Tests;

[Collection("Native scene output")]
public sealed class SettlementDamageFamilyCaptureTests
{
    public static bool Enabled => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FORGELINE_SETTLEMENT_CAPTURE_OUTPUT"));
    private static readonly string[] Families = ["house_cottage", "apartment_brick", "shop_corner", "hall_works", "barn_red", "shed_wood",
        "house_shell", "office", "church", "silo", "water_tower", "smokestack", "tank"];
    private static readonly RenderQuality[] Qualities = [RenderQuality.Low, RenderQuality.Medium];
    private static readonly float[] Distances = [120, 420];
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, IncludeFields = true };

    [Fact(Skip = "Set FORGELINE_SETTLEMENT_CAPTURE_OUTPUT for the coordinated all-family native capture slot.", SkipUnless = nameof(Enabled))]
    public void CaptureAllThirteenFamiliesAtBothDistancesAndQualityProfiles()
    {
        string root = Root(), output = Path.GetFullPath(Environment.GetEnvironmentVariable("FORGELINE_SETTLEMENT_CAPTURE_OUTPUT")!, root);
        Assert.False(Directory.Exists(output), "Use a fresh output directory."); Directory.CreateDirectory(output);
        string head = Git("rev-parse", "HEAD"); Assert.Empty(Git("status", "--porcelain=v1"));
        string version = typeof(SimpleInstanceRenderer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Assert.Contains(head, version, StringComparison.OrdinalIgnoreCase);
        bool warp = Environment.GetEnvironmentVariable("FORGELINE_SETTLEMENT_CAPTURE_WARP") == "1";
        RuntimeAssetCatalog assets = RuntimeAssetCatalog.Load(Path.Combine(root, "assets/runtime"));
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Settlement Damage Families", 1920, 1080));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = warp,
            AllowSoftwareAdapterFallback = warp, EnableVSync = false, EnableDebugLayer = false });
        int width = graphics.Diagnostics.Surface.Width, height = graphics.Diagnostics.Surface.Height;
        SceneLightingSettings lighting = SceneLightingSettings.Default;
        var records = new List<object>(); var html = new List<string> { "<!doctype html><meta charset=utf-8><title>Settlement damage families</title>",
            "<style>body{background:#16191b;color:#eee;font:16px sans-serif}img{width:min(100%,960px)}figure{margin:2em 0}</style>",
            "<h1>Settlement damage families</h1><p>Every picture shows one building in its four states: intact and damaged above, ruined and rubble below. Each quarter is the middle of a picture of its own, so no state hides another and all have the same look. No visual acceptance is inferred from capture completion.</p>" };
        foreach (RenderQuality requested in Qualities)
        {
            RenderQualityProfile profile = new RenderQualitySettings { Quality = requested }.Resolve(graphics.SupportsPostProcessing,
                graphics.Diagnostics.Device.IsSoftwareAdapter, width, height, 3, shadowsSupported: graphics.SupportsDirectionalShadows,
                atmosphereSupported: graphics.SupportsAtmosphere, occlusionSupported: graphics.SupportsAmbientOcclusion);
            graphics.ConfigureSceneOutput(new(profile.LinearScene, lighting.Exposure, true));
            graphics.ConfigureDirectionalShadows(profile.Shadows);
            graphics.ConfigureAtmosphere(GraphicsAtmosphereSettings.Default with { Quality = profile.Atmosphere });
            graphics.ConfigureAmbientOcclusion(profile.AmbientOcclusion);
            graphics.ConfigurePostProcessing(profile.PostProcessing);
            foreach (string family in Families)
            {
                SettlementModel model = SettlementCatalog.Models[SettlementCatalog.IndexOf(family)];
                // One building at a time. Next to each other, the yards would give them different looks.
                var building = new SettlementObject(SettlementCatalog.IndexOf(family), 512000, 0, 512000, 0, 1000, 255);
                var scenery = ChunkDecorationFixture.Settlement(new SettlementPlan([building], [], [], [], [], null));
                using var renderer = new SimpleInstanceRenderer(graphics, assets, lodDiameterScale: profile.LodDiameterScale,
                    textureDetail: profile.Textures, vegetationMotion: false, environment: profile.Environment)
                    { ScenerySelectsOnCard = true, ThinsScenery = false, AnimateCollapses = false };
                foreach (float distance in Distances)
                {
                    var camera = ChunkDecorationFixture.Camera(new(512, model.Height / 3000f, 512), distance);
                    byte[] first = new byte[width * height * 4];
                    var states = new List<byte[]>();
                    foreach (SettlementBuildingStage stage in Enum.GetValues<SettlementBuildingStage>())
                    {
                        KnownSettlementBuilding[] known = stage == SettlementBuildingStage.Intact ? [] : [new(0, stage, 1, null)];
                        var world = new RenderWorld(); world.Replace(new(new(1), TimeSpan.FromMilliseconds(50), 0, [], sessionId: new(1 + (ulong)stage))
                            { ChunkDecorations = scenery, SettlementDamage = new(new(1), Array.AsReadOnly(known), [], 1) });
                        Draw(world); renderer.SettleDetail(TimeSpan.FromSeconds(30));
                        byte[] picture = Draw(world); Assert.Equal(picture, Draw(world));
                        Assert.True(renderer.DetailSettled);
                        Assert.True(picture.Chunk(4).Select(pixel => BitConverter.ToUInt32(pixel)).Distinct().Count() > 2);
                        Assert.True(renderer.Decorations!.OnCard); Assert.Equal(0, renderer.DecorationDiagnostics.Render.FallbackMeshInstances);
                        Assert.DoesNotContain(states, other => other.AsSpan().SequenceEqual(picture));
                        states.Add(picture);
                        for (int y = 0; y < height / 2; y++)
                            picture.AsSpan(((y + height / 4) * width + width / 4) * 4, width / 2 * 4)
                                .CopyTo(first.AsSpan(((y + (int)stage / 2 * (height / 2)) * width + (int)stage % 2 * (width / 2)) * 4));
                    }
                    string name = $"{family}-{distance:0}m-{requested.ToString().ToLowerInvariant()}-effective-{profile.Active.ToString().ToLowerInvariant()}-{(warp ? "warp" : "native")}.png";
                    TerrainCaptureImage.WritePng(Path.Combine(output, name), width, height, first);
                    records.Add(new { family, requested, effective = profile.Active, profile, software = graphics.Diagnostics.Device.IsSoftwareAdapter,
                        distance, width, height, camera = camera.CaptureState(), image = name, sha256 = Convert.ToHexString(SHA256.HashData(first)),
                        fixture = new { building.X, building.Z, originalMesh = SettlementCatalog.Models[building.Model].AssetId,
                            quarters = Enum.GetNames<SettlementBuildingStage>() },
                        renderer.DecorationDiagnostics, scope = "Four copied final states; no collapse/fire age or frame-time measurement." });
                    html.Add($"<figure><figcaption>{family}, {distance:0}m, requested {requested}, effective {profile.Active}, {(warp ? "WARP functional" : "native")}</figcaption><img src='{name}'></figure>");

                    byte[] Draw(RenderWorld world)
                    {
                        GraphicsShadowCascades shadows = DirectionalShadowProjection.Create(camera.CaptureState(), lighting, profile.Shadows);
                        renderer.Prepare(camera, world, new(width, height, 1, shadows, profile.Shadows.MaximumCasters));
                        byte[] pixels = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
                        {
                            if (graphics.Atmosphere.Enabled) context.SetAtmosphereView(SceneAtmosphereSettings.CreateView(camera, context.Width, context.Height));
                            context.BeginDirectionalShadowPass(shadows);
                            for (int view = 0; view < shadows.Count; view++)
                            {
                                if (view > 0) context.SelectShadowCascade(view);
                                renderer.RenderShadow(context, camera, world, 1, shadows[view], profile.Shadows.MaximumCasters, profile.Shadows.MaximumDraws);
                            }
                            context.EndDirectionalShadowPass();
                            if (graphics.AmbientOcclusion.Enabled)
                                context.SetAmbientOcclusionView(GraphicsAmbientOcclusionView.From(camera.GetMatrices(context.Width, context.Height).Projection, camera.Distance));
                            renderer.Render(context, camera, world, 1); context.BeginPass(GraphicsFramePass.Overlay);
                        });
                        renderer.Submit(); renderer.Retire(); return pixels;
                    }
                }
            }
        }
        File.WriteAllText(Path.Combine(output, "contact-sheet.html"), string.Join(Environment.NewLine, html));
        File.WriteAllText(Path.Combine(output, "manifest.json"), JsonSerializer.Serialize(new { sourceCommit = head, sourceClean = true, version,
            assemblySha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(SimpleInstanceRenderer).Assembly.Location))),
            catalogSignature = assets.Manifest.ContentSignature, software = graphics.Diagnostics.Device.IsSoftwareAdapter,
            qualification = warp ? "Functional capture only; software profile downgrade is recorded and does not establish Medium/reference-machine acceptance." :
                "Native images requiring human review; no performance acceptance is inferred.", records }, Json));
        Assert.Equal(52, records.Count);

        string Git(params string[] arguments)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!; string text = process.StandardOutput.ReadToEnd(), error = process.StandardError.ReadToEnd(); process.WaitForExit();
            Assert.True(process.ExitCode == 0, error); return text.Trim();
        }
    }
    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "ForgeLine.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException();
    }
}
