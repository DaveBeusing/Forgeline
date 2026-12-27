using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Graphics;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Presentation.Tests.WorldSelection;

[Collection("Native scene output")]
public sealed class HiddenObjectTests
{
    private const int Width = 480, Height = 270;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void LeavingOutHiddenObjectsNeverChangesThePicture(bool assets, bool highlights)
    {
        using var stage = new Stage();
        using SimpleInstanceRenderer less = stage.CreateRenderer(assets, highlights), all = stage.CreateRenderer(assets, highlights);
        all.LeavesOutHidden = false;
        var battle = new SelectionBattle(3000, half: 170);
        var random = new Random(603);
        var camera = new RtsCamera(new() { InitialDistance = 40 });
        long shown = 0, hidden = 0;
        for (int picture = 0; picture < 60; picture++)
        {
            if (picture % 3 == 0) battle.Tick();
            RtsCameraState state = camera.CaptureState();
            // Small steps, then a jump to another place and direction.
            camera.ApplyState(picture % 6 != 5 ? state with { YawRadians = state.YawRadians + .1f, Target = state.Target + new Vector3(1, 0, 1) } : state with
            {
                Target = new(random.NextSingle() * 240 - 120, 0, random.NextSingle() * 240 - 120), YawRadians = random.NextSingle() * 6,
                PitchRadians = -.3f - random.NextSingle() * .9f, Distance = 25 + random.NextSingle() * 120
            });
            byte[] expected = stage.Draw(all, camera, battle, picture, highlights), actual = stage.Draw(less, camera, battle, picture, highlights);
            Assert.True(expected.AsSpan().SequenceEqual(actual), $"Picture {picture} differs.");
            shown += less.LastDiagnostics.ChosenByGraphicsCard; hidden += less.LastDiagnostics.HiddenInstances;
            Assert.Equal(0, all.LastDiagnostics.HiddenInstances);
        }
        Assert.True(hidden > shown / 10, $"{hidden} of {shown} objects were hidden.");
    }

    [Fact]
    public void FromFarAwayNothingIsCompared()
    {
        using var stage = new Stage();
        using SimpleInstanceRenderer renderer = stage.CreateRenderer(false, false);
        var battle = new SelectionBattle(2000, half: 100);
        var camera = new RtsCamera(new() { InitialDistance = SimpleInstanceRenderer.FarthestHiding + 1, MaximumDistance = 4000 });
        for (int picture = 0; picture < 5; picture++) stage.Draw(renderer, camera, battle, picture, false);
        Assert.True(renderer.LastDiagnostics.ChosenByGraphicsCard > 0);
        Assert.Equal(0, renderer.LastDiagnostics.HiddenInstances);
    }

    private sealed class Stage : IDisposable
    {
        private readonly WindowsPlatform _platform = new();
        private readonly ForgeLine.Platform.IWindow _window;
        private readonly IGraphicsDevice _graphics;

        internal Stage()
        {
            _window = _platform.CreateWindow(new("FORGELINE Hidden Object Test", Width, Height));
            _graphics = GraphicsDeviceFactory.CreateForWindow(_window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
            _graphics.ConfigureSceneOutput(new(true, 1, false));
            _graphics.ConfigureParticleDepth(true);
        }

        internal SimpleInstanceRenderer CreateRenderer(bool assets, bool highlights) =>
            new(_graphics, assets ? CardSelectionTests.Assets.Value : null, unitHighlights: highlights) { SelectsOnCard = true, WritesFromTables = true };

        internal byte[] Draw(SimpleInstanceRenderer renderer, RtsCamera camera, SelectionBattle battle, int picture, bool highlights)
        {
            float alpha = picture % 3 / 3f;
            double seconds = picture * .02;
            if (highlights) renderer.ConfigureHighlights(new(SelectionBattle.Player, Selected: [.. battle.Instances.Take(20).Select(static item => item.Entity)]), new TacticalDisplaySettings(), 1);
            renderer.Prepare(camera, battle.World, new(Width, Height, alpha, null, 0, seconds));
            byte[] result = _graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                renderer.Render(context, camera, battle.World, alpha, seconds);
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            renderer.Submit(); renderer.Retire();
            _graphics.WaitForIdle();
            return result;
        }

        public void Dispose() { _graphics.Dispose(); _window.Dispose(); _platform.Dispose(); }
    }
}
