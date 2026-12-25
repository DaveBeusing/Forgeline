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
}
