using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Presentation.Tests.EffectSubmission;

/// <summary>Explosions in fixed moments. At their brightest, they still have to show flames instead of a white disc.</summary>
[Collection("Native scene output")]
public sealed class ExplosionBrightnessTests
{
    private const int Width = 320, Height = 180;
    private static readonly VfxEffectKind[] Kinds =
    [
        VfxEffectKind.ExplosionSmall, VfxEffectKind.ExplosionMedium, VfxEffectKind.ExplosionVehicle,
        VfxEffectKind.ExplosionAmmunitionSecondary, VfxEffectKind.ExplosionBuilding
    ];
    private static readonly int[] TenthsOfASecond = [1, 2, 3, 5];

    /// <summary>Optional folder for a sheet of all pictures: one row for each explosion and distance, one column for each moment.</summary>
    private static readonly string? Output = Environment.GetEnvironmentVariable("FORGELINE_EXPLOSION_OUTPUT");

    [Theory]
    [InlineData(MatchDaylight.ClearDay, .16f)]
    [InlineData(MatchDaylight.Overcast, .16f)]
    [InlineData(MatchDaylight.Dusk, .1f)]
    [InlineData(MatchDaylight.Night, .05f)]
    public void FireballsShowTheirFlamesInTheirBrightestMoment(MatchDaylight daylight, float ground)
    {
        RuntimeAssetCatalog catalog = RuntimeAssetCatalog.Load(Path.Combine(Root(), "assets/runtime"));
        SceneLightingSettings lighting = MatchDaylightPresets.Lighting(daylight, SceneLightingSettings.Default);
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Explosions", Width, Height));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        graphics.ConfigureSceneOutput(new(true, lighting.Exposure, true));
        graphics.ConfigureParticleDepth(true);
        graphics.ConfigurePostProcessing(new() { InSteps = true, Look = lighting.Look });
        int width = graphics.Diagnostics.Surface.Width, height = graphics.Diagnostics.Surface.Height;
        var background = new GraphicsColor(ground, ground * .95f, ground * .7f, 1) { IsSceneLight = true };
        float[] distances = Output is null ? [120] : [40, 120, 420];
        byte[] sheet = new byte[width * TenthsOfASecond.Length * height * Kinds.Length * distances.Length * 4];
        var failures = new List<string>();
        for (int row = 0; row < Kinds.Length * distances.Length; row++)
        {
            VfxEffectKind kind = Kinds[row / distances.Length];
            float distance = distances[row % distances.Length];
            using var particles = new ParticleVfxRenderer(graphics, catalog, new(ParticleQuality.Medium), lighting);
            var camera = new RtsCamera(new() { InitialTarget = new(0, 3, 0), InitialDistance = distance });
            var world = new RenderWorld();
            world.Replace(new(new(1), TimeSpan.FromMilliseconds(50), 1, [ParticleEffectSubmissionTests.Effect(7, kind)]));
            byte[] empty = graphics.CaptureFrame(background, static context => context.BeginPass(GraphicsFramePass.Overlay));
            particles.Prepare(world, camera, width, height, 0);
            for (int moment = 0, tenths = 0; moment < TenthsOfASecond.Length; moment++)
            {
                for (; tenths < TenthsOfASecond[moment]; tenths++) particles.Prepare(world, camera, width, height, .1);
                byte[] picture = graphics.CaptureFrame(background, context =>
                {
                    particles.Render(context, camera);
                    context.BeginPass(GraphicsFramePass.Overlay);
                });
                int fire = 0, burnt = 0;
                float least = 255, most = 0;
                for (int i = 0; i < picture.Length; i += 4)
                {
                    int red = Math.Max(picture[i], picture[i + 2]), blue = Math.Min(picture[i], picture[i + 2]), green = picture[i + 1];
                    // Fire is bright and warm, or so bright that nothing of its color is left.
                    if (red < 200 || red < Math.Max(empty[i], empty[i + 2]) + 20 || red - blue < 40 && blue < 240) continue;
                    fire++;
                    if (green >= 240 && blue >= 240) burnt++;
                    least = Math.Min(least, green); most = Math.Max(most, green);
                }
                // The two smallest explosions are mostly earth.
                bool burns = distance == 120 && row / distances.Length >= 2;
                if (burns && fire < 20) failures.Add($"{kind} at .{TenthsOfASecond[moment]} s shows no fire");
                if (distance == 120 && burnt > fire * .15f) failures.Add($"{kind} at .{TenthsOfASecond[moment]} s: {100 * burnt / fire} % of {fire} pixels are white");
                if (burns && fire >= 20 && most - least < 60) failures.Add($"{kind} at .{TenthsOfASecond[moment]} s is flat: {least} to {most}");
                for (int y = 0; y < height; y++)
                    picture.AsSpan(y * width * 4, width * 4).CopyTo(sheet.AsSpan(((row * height + y) * TenthsOfASecond.Length + moment) * width * 4));
            }
            graphics.WaitForIdle();
        }
        if (Output is not null)
        {
            Directory.CreateDirectory(Output);
            TerrainCaptureImage.WritePng(Path.Combine(Output, $"explosions-{daylight}.png"), width * TenthsOfASecond.Length, sheet.Length / 4 / (width * TenthsOfASecond.Length), sheet);
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "ForgeLine.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException();
    }
}
