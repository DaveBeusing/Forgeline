using System.Globalization;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>The speeds a player may choose. They pace whole ticks and never change what a tick does.</summary>
public static class GameSpeed
{
    public const double Normal = 1;
    private static readonly double[] StepsArray = [.5, Normal, 2, 4];
    private static readonly string[] LabelsArray = ["0.5X", "1X", "2X", "4X"];

    public static ReadOnlySpan<double> Steps => StepsArray;

    public static ReadOnlySpan<string> Labels => LabelsArray;

    public static bool IsSupported(double speed) => Array.IndexOf(StepsArray, speed) >= 0;

    /// <summary>The next supported speed in the given direction, or the current speed at the end of the range.</summary>
    public static double Step(double current, int direction)
    {
        if (direction > 0)
        {
            foreach (double speed in StepsArray)
                if (speed > current) return speed;
        }
        else if (direction < 0)
        {
            for (int index = StepsArray.Length - 1; index >= 0; index--)
                if (StepsArray[index] < current) return StepsArray[index];
        }
        return current;
    }

    public static string Format(double speed) => speed.ToString("0.##", CultureInfo.InvariantCulture) + "X";
}

public readonly record struct GameSpeedView(bool Visible, double Requested, double? Achieved, int HoveredStep)
{
    /// <summary>The machine misses the requested speed by more than measurement noise.</summary>
    public bool IsBehind => Achieved is { } achieved && achieved < Requested * .9;
}

/// <summary>Turns pointer and key presses into a requested speed. The simulation host applies it.</summary>
public sealed class GameSpeedControl
{
    public int HoveredStep { get; private set; } = -1;
    public bool PointerCaptured { get; private set; }

    /// <summary>Returns the newly requested speed, or null when the player changed nothing.</summary>
    public double? Update(InputState input, in GameplayHudLayout layout, GameplayBindingRegistry bindings,
        double current, bool blocked = false, bool pointerBlocked = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(bindings);
        HoveredStep = -1;
        PointerCaptured = false;
        if (blocked) return null;
        int direction = 0;
        if (Pressed(GameplayAction.SlowerGame)) direction--;
        if (Pressed(GameplayAction.FasterGame)) direction++;
        double requested = GameSpeed.Step(current, direction);

        if (!pointerBlocked && input.HasPointerPosition)
        {
            HoveredStep = layout.GameSpeedStepAt(input.PointerPosition);
            PointerCaptured = HoveredStep >= 0;
            if (input.TryGetMousePressPosition(PlatformMouseButton.Left, out var press))
            {
                int pressed = layout.GameSpeedStepAt(press);
                PointerCaptured |= pressed >= 0;
                if (pressed >= 0) requested = GameSpeed.Steps[pressed];
            }
        }
        return requested == current ? null : requested;

        bool Pressed(GameplayAction action) =>
            bindings.Key(action) is not PlatformKey.Unknown and var key && input.WasKeyPressed(key);
    }
}

/// <summary>Measures the speed of the last full second, so that the display follows a machine that falls behind.</summary>
public sealed class GameSpeedMonitor
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(1);
    private double _requested;
    private TimeSpan _startedAt;
    private ulong _startedTicks;
    private bool _running;

    public double? Achieved { get; private set; }

    public void Update(TimeSpan now, ulong completedTicks, TimeSpan tickDuration, double requested, bool running)
    {
        if (!running || !_running || requested != _requested || completedTicks < _startedTicks || now < _startedAt)
        {
            _running = running;
            _requested = requested;
            _startedAt = now;
            _startedTicks = completedTicks;
            Achieved = null;
            return;
        }
        TimeSpan elapsed = now - _startedAt;
        if (elapsed < Window) return;
        Achieved = (completedTicks - _startedTicks) * tickDuration.TotalSeconds / elapsed.TotalSeconds;
        _startedAt = now;
        _startedTicks = completedTicks;
    }
}

/// <summary>Reports critical alerts that should bring a fast game back to normal speed.</summary>
public sealed class CriticalAlertSpeedTrigger
{
    // A supply warning can come and go within seconds and must not fight the player's choice.
    private const ulong RepeatSeconds = 30;
    private readonly Dictionary<PlayerAlertState, SimulationTick> _reported = [];
    private SimulationSessionId _session;

    /// <summary>True when a critical alert started that this snapshot shows for the first time.</summary>
    public bool Observe(ActionableAlertSnapshot? alerts, int ticksPerSecond, out string label)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(ticksPerSecond, 1);
        label = string.Empty;
        if (alerts is null) return false;
        if (alerts.Session != _session)
        {
            _session = alerts.Session;
            _reported.Clear();
        }
        bool triggered = false;
        foreach (ActionableAlert alert in alerts.Alerts)
        {
            if (alert.Severity != AlertSeverity.Critical) continue;
            SimulationTick started = alert.Identity.Started;
            if (_reported.TryGetValue(alert.Identity.Kind, out SimulationTick last) &&
                started.Value < last.Value + RepeatSeconds * (ulong)ticksPerSecond) continue;
            _reported[alert.Identity.Kind] = started;
            if (!triggered) label = alert.Label;
            triggered = true;
        }
        return triggered;
    }
}
