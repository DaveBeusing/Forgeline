using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform.Windows;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

/// <summary>The brightness of the same open ground in the finished picture, at every time of day.</summary>
[Collection("Native scene output")]
public sealed class DaylightBrightnessTests
{
    private static readonly (string Name, Vector3 Color)[] Grounds =
        [("grass", new(.16f, .17f, .07f)), ("dirt", new(.24f, .16f, .09f)), ("concrete", new(.17f, .165f, .15f))];

    [Fact]
    public void GroundTellsTheTimeOfDayApart()
    {
        using var screen = new Screen();
        IGraphicsDevice graphics = screen.Graphics;
        foreach ((string name, Vector3 color) in Grounds)
        {
            float day = Brightness(graphics, color, MatchDaylight.ClearDay, 1);
            float overcast = Brightness(graphics, color, MatchDaylight.Overcast, 1), night = Brightness(graphics, color, MatchDaylight.Night, 1);
            TestContext.Current.SendDiagnosticMessage($"{name}: clear day {day:F0}, overcast {overcast:F0}, night {night:F0}");
            Assert.True(overcast <= day * .9f, $"{name}: overcast {overcast:F0}, clear day {day:F0}");
            Assert.True(night <= day * .65f, $"{name}: night {night:F0}, clear day {day:F0}");
            // Dark ground is still ground, and a player who wants a brighter night gets one.
            Assert.True(night > 30, $"{name}: night {night:F0}");
            Assert.True(Brightness(graphics, color, MatchDaylight.Night, 1.5f) > night * 1.15f, $"{name}: the player's brightness does nothing");
        }
    }

    /// <summary>Snow and sand are paler than any temperate ground. They still have to look like night.</summary>
    [Fact]
    public void PaleGroundGetsDarkAtNightToo()
    {
        using var screen = new Screen();
        foreach ((string climate, Vector3 color) in (ReadOnlySpan<(string, Vector3)>)[(BiomeProfiles.Winter, new(.62f, .66f, .70f)), (BiomeProfiles.Desert, new(.42f, .33f, .21f))])
        {
            float day = Brightness(screen.Graphics, color, MatchDaylight.ClearDay, 1, climate), night = Brightness(screen.Graphics, color, MatchDaylight.Night, 1, climate);
            TestContext.Current.SendDiagnosticMessage($"{climate}: clear day {day:F0}, night {night:F0}");
            Assert.True(night <= day * .75f, $"{climate}: night {night:F0}, clear day {day:F0}");
        }
    }

    private sealed class Screen : IDisposable
    {
        private readonly WindowsPlatform _platform = new();
        private readonly ForgeLine.Platform.IWindow _window;
        internal IGraphicsDevice Graphics { get; }

        internal Screen()
        {
            _window = _platform.CreateWindow(new("FORGELINE Daylight", 64, 64));
            Graphics = GraphicsDeviceFactory.CreateForWindow(_window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        }

        public void Dispose() { Graphics.Dispose(); _window.Dispose(); _platform.Dispose(); }
    }

    private static float Brightness(IGraphicsDevice graphics, Vector3 color, MatchDaylight daylight, float player, string? climate = null)
    {
        SceneLightingSettings standard = SceneLightingSettings.Default;
        SceneLightingSettings light = MatchDaylightPresets.Lighting(daylight, standard with { Exposure = standard.Exposure * player });
        light = BiomeLook.For(climate).Light(light, daylight);
        // The exposure may follow the scene, but only within a battle. Here every picture stands alone.
        graphics.ConfigureSceneOutput(new(true, light.Exposure, true));
        graphics.ConfigurePostProcessing(new() { InSteps = true, Look = light.Look with { Exposure = default } });
        Vector3 lit = color * (light.AmbientColor * light.AmbientIntensity +
            light.DirectionalColor * (light.DirectionalIntensity * Vector3.Normalize(light.DirectionToLight).Y / MathF.PI));
        byte[] picture = graphics.CaptureFrame(new GraphicsColor(lit.X, lit.Y, lit.Z, 1) { IsSceneLight = true }, static context => context.BeginPass(GraphicsFramePass.Overlay));
        int middle = picture.Length / 8 * 4;
        return .2126f * picture[middle] + .7152f * picture[middle + 1] + .0722f * picture[middle + 2];
    }
}
