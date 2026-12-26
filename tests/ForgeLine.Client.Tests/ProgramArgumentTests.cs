using System.Numerics;
using ForgeLine.Presentation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class ProgramArgumentTests
{
    [Theory]
    [InlineData("CloseTactical", true)]
    [InlineData("NormalGameplay", true)]
    [InlineData("Strategic", true)]
    [InlineData("Overview", true)]
    [InlineData("Sweep", true)]
    [InlineData("invalid", false)]
    [InlineData("999", false)]
    public void ReferenceZoomValidatesPresetName(string zoom, bool expected)
    {
        Assert.Equal(expected, Program.TryParseArguments(["--reference-zoom", zoom], out _, out _, out _, out _));
        Assert.False(Program.TryParseArguments(["--reference-zoom"], out _, out _, out _, out _));
    }

    [Theory]
    [InlineData(2048)]
    [InlineData(4096)]
    public void AMatchCanStartWithTheCompleteMapOnScreen(int side)
    {
        AxisAlignedBounds map = new(Vector3.Zero, new(side, 80, side));
        var camera = new RtsCamera((new ClientUserSettings() with { StartInOverview = true }).CreateCameraSettings(new(300, 0, 300), map));
        camera.Update(default, .05f, 1920, 1080);

        Assert.Equal(camera.Settings.MaximumDistance, camera.Distance);
        foreach (float x in new[] { 0f, side })
            foreach (float z in new[] { 0f, side })
                Assert.True(camera.WorldToScreen(new(x, 0, z), 1920, 1080).IsVisible, $"{x} {z}");
        Assert.True(new ClientUserSettings().CreateCameraSettings(default, map).InitialDistance < 200);
    }

    [Theory]
    [InlineData("split-basin", true)]
    [InlineData("split-basin.directorate.v1", true)]
    [InlineData("central-divide", true)]
    [InlineData("unknown", false)]
    public void RegisteredScenarioArgumentIsBounded(string scenario, bool expected)
    {
        Assert.Equal(expected, Program.TryParseArguments(["--scenario", scenario], out _, out _, out _, out _));
        Assert.False(Program.TryParseArguments(["--scenario"], out _, out _, out _, out _));
    }

    [Fact]
    public void QualificationArgumentsAcceptIsolatedSettingsRoot()
    {
        bool parsed =
            Program.TryParseArguments(
                [
                    "--smoke-test",
                    "--render-stress",
                    "1000",
                    "--visual-qualification-output",
                    "artifacts/report.json",
                    "--settings-root",
                    "artifacts/settings"
                ],
                out bool smokeTest,
                out int renderInstanceCount,
                out string? visualQualificationOutput,
                out string? settingsRoot);

        Assert.True(
            parsed);
        Assert.True(
            smokeTest);
        Assert.Equal(
            1000,
            renderInstanceCount);
        Assert.Equal(
            "artifacts/report.json",
            visualQualificationOutput);
        Assert.Equal(
            "artifacts/settings",
            settingsRoot);
    }

    [Fact]
    public void MissingSettingsRootValueIsRejected()
    {
        bool parsed =
            Program.TryParseArguments(
                ["--settings-root"],
                out _,
                out _,
                out _,
                out _);

        Assert.False(
            parsed);
    }
    [Fact]
    public void StudioSplashBypassFlagIsAccepted()
    {
        bool parsed = Program.TryParseArguments(
            ["--skip-splash", "--settings-root", "artifacts/settings"],
            out bool smokeTest,
            out int renderInstances,
            out _,
            out string? settingsRoot);
        Assert.True(parsed);
        Assert.False(smokeTest);
        Assert.Equal(0, renderInstances);
        Assert.Equal("artifacts/settings", settingsRoot);
    }

    [Fact]
    public void ASweepCoversTheWholeZoomRangeInBothDirections()
    {
        AxisAlignedBounds map = new(Vector3.Zero, new(3072, 80, 3072));
        var camera = new RtsCamera((new ClientUserSettings() with { ZoomSweep = true }).CreateCameraSettings(new(1500, 0, 1500), map));
        var sweep = new CameraZoomSweep();
        Assert.Equal(camera.Settings.MinimumDistance, camera.Distance);

        int outward = FramesUntil(() => camera.Distance >= camera.Settings.MaximumDistance * .999f);
        int inward = FramesUntil(() => camera.Distance <= camera.Settings.MinimumDistance * 1.001f);
        // Fast enough for a brisk hand, slow enough that no frame skips a large part of the range.
        Assert.InRange(outward, 180, 600);
        Assert.InRange(inward, 180, 600);

        int FramesUntil(Func<bool> reached)
        {
            int frames = 0;
            while (!reached() && frames < 5_000)
            {
                camera.Update(default(ForgeLine.Input.RtsCameraInputFrame) with { ZoomSteps = sweep.Next(1 / 60f, camera) }, 1 / 60f, 1920, 1080);
                frames++;
            }
            return frames;
        }
    }
}
