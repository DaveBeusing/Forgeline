using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class GameSpeedTests
{
    [Theory]
    [InlineData(1, 1, 2)]
    [InlineData(4, 1, 4)]
    [InlineData(1, -1, .5)]
    [InlineData(.5, -1, .5)]
    [InlineData(.25, 1, .5)]
    [InlineData(.25, -1, .25)]
    public void StepsStayInsideTheOfferedRange(double current, int direction, double expected) =>
        Assert.Equal(expected, GameSpeed.Step(current, direction));

    [Fact]
    public void KeysAndButtonsRequestASpeedAndOnlyButtonsCaptureThePointer()
    {
        GameplayHudLayout layout = GameplayHudLayout.Create(1920, 1080, 96);
        var control = new GameSpeedControl();
        var input = new InputState();
        input.BeginFrame();
        input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown, PlatformKey.O));
        Assert.Null(control.Update(input, layout, GameplayBindingRegistry.Default, 1, blocked: true));
        Assert.Equal(2, control.Update(input, layout, GameplayBindingRegistry.Default, 1));
        input.BeginFrame();
        Assert.Null(control.Update(input, layout, GameplayBindingRegistry.Default, 2));

        HudRect fastest = layout.GameSpeedStepBounds(3);
        var center = new Vector2(fastest.X + fastest.Width / 2, fastest.Y + fastest.Height / 2);
        input.Apply(PlatformInputEvent.PointerMoved((int)center.X, (int)center.Y));
        Assert.Null(control.Update(input, layout, GameplayBindingRegistry.Default, 2));
        Assert.True(control.PointerCaptured);
        Assert.Equal(3, control.HoveredStep);
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Left,
            (int)center.X, (int)center.Y));
        Assert.Null(control.Update(input, layout, GameplayBindingRegistry.Default, 2, pointerBlocked: true));
        Assert.Equal(4, control.Update(input, layout, GameplayBindingRegistry.Default, 2));
        input.BeginFrame();
        input.Apply(PlatformInputEvent.PointerMoved(960, 540));
        Assert.Null(control.Update(input, layout, GameplayBindingRegistry.Default, 4));
        Assert.False(control.PointerCaptured);
    }

    [Fact]
    public void SavedBindingsKeepAKeyThatIsNowAlsoADefault()
    {
        var registry = new GameplayBindingRegistry(new GameplayBindings().With(GameplayAction.Stop, PlatformKey.O));
        Assert.Equal(PlatformKey.O, registry.Key(GameplayAction.Stop));
        Assert.Equal(PlatformKey.Unknown, registry.Key(GameplayAction.FasterGame));
        Assert.Equal(PlatformKey.I, registry.Key(GameplayAction.SlowerGame));
        // A deliberate conflict is still refused.
        Assert.Throws<InvalidDataException>(() => new GameplayBindingRegistry(new GameplayBindings()
            .With(GameplayAction.Stop, PlatformKey.O).With(GameplayAction.FasterGame, PlatformKey.O)));
    }

    [Fact]
    public void AchievedSpeedFollowsTheLastSecondAndMarksAMachineThatFallsBehind()
    {
        var monitor = new GameSpeedMonitor();
        TimeSpan tick = TimeSpan.FromMilliseconds(50);
        monitor.Update(TimeSpan.Zero, 100, tick, 4, true);
        monitor.Update(TimeSpan.FromSeconds(.5), 140, tick, 4, true);
        Assert.Null(monitor.Achieved);
        monitor.Update(TimeSpan.FromSeconds(1), 180, tick, 4, true);
        Assert.Equal(4, monitor.Achieved!.Value, 6);
        Assert.False(new GameSpeedView(true, 4, monitor.Achieved, -1).IsBehind);
        monitor.Update(TimeSpan.FromSeconds(2), 220, tick, 4, true);
        Assert.Equal(2, monitor.Achieved!.Value, 6);
        Assert.True(new GameSpeedView(true, 4, monitor.Achieved, -1).IsBehind);
        monitor.Update(TimeSpan.FromSeconds(3), 220, tick, 4, false);
        Assert.Null(monitor.Achieved);
        Assert.False(new GameSpeedView(true, 4, null, -1).IsBehind);
    }

    [Fact]
    public void OnlyNewCriticalAlertsBringTheGameBackToNormalSpeed()
    {
        var trigger = new CriticalAlertSpeedTrigger();
        Assert.False(trigger.Observe(null, 20, out _));
        Assert.False(trigger.Observe(Alerts(10, AlertSeverity.Warning, 10), 20, out _));
        Assert.True(trigger.Observe(Alerts(20, AlertSeverity.Critical, 20), 20, out string label));
        Assert.Equal("CORE", label);
        Assert.False(trigger.Observe(Alerts(300, AlertSeverity.Critical, 20), 20, out _));
        // The same kind flickers within 30 seconds, then starts again later.
        Assert.False(trigger.Observe(Alerts(400, AlertSeverity.Critical, 400), 20, out _));
        Assert.True(trigger.Observe(Alerts(900, AlertSeverity.Critical, 900), 20, out _));

        static ActionableAlertSnapshot Alerts(ulong tick, AlertSeverity severity, ulong started) =>
            new(new(1), new(tick), new(1), [new(new(new(1), PlayerAlertState.CommandCoreDamaged, new(started)), severity,
                EntityId.Invalid, "CORE", default, default)]);
    }

    [Theory]
    [InlineData(1280, 720, 96u, 1f)]
    [InlineData(1920, 1080, 96u, 1f)]
    [InlineData(1920, 1080, 96u, 2f)]
    [InlineData(3840, 2160, 192u, 1f)]
    public void TheSpeedControlCoversNoOtherHudRegion(int width, int height, uint dpi, float uiScale)
    {
        GameplayHudLayout layout = GameplayHudLayout.Create(width, height, dpi, uiScale);
        HudRect row = layout.GameSpeedBounds;
        Assert.False(row.IsEmpty);
        foreach (HudRect other in new[] { layout.TopStatusBar, layout.AlertStack, layout.Minimap, layout.SecondaryView, layout.OnboardingBounds })
            Assert.False(row.Intersects(other));
        for (int step = 1; step < GameSpeed.Steps.Length; step++)
            Assert.False(layout.GameSpeedStepBounds(step).Intersects(layout.GameSpeedStepBounds(step - 1)));
    }
}
