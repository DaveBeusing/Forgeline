using System.Diagnostics;
using ForgeLine.Platform.Windows;

namespace ForgeLine.Client;

/// <summary>Keeps an even distance between frames. Belongs to the render thread.</summary>
internal sealed class FrameLimiter : IDisposable
{
    internal const int MenuLimit = 60;
    internal const int InactiveLimit = 30;
    // Sleeping can end late. The rest is waited for actively.
    private static readonly TimeSpan ActiveWait = TimeSpan.FromMilliseconds(1);

    private readonly WindowsPreciseWait? _timer;
    private readonly Func<long> _timestamp;
    private readonly Action<TimeSpan> _sleep;
    private readonly long _frequency;
    private long _next;
    private int _limit;

    internal FrameLimiter()
    {
        _timer = new();
        _timestamp = Stopwatch.GetTimestamp;
        _sleep = _timer.Wait;
        _frequency = Stopwatch.Frequency;
    }

    internal FrameLimiter(Func<long> timestamp, Action<TimeSpan> sleep, long frequency) =>
        (_timestamp, _sleep, _frequency) = (timestamp, sleep, frequency);

    /// <summary>The lowest limit that applies. 0 means none.</summary>
    internal static int Resolve(int selected, bool menu, bool active)
    {
        int limit = selected;
        if (menu) limit = limit == 0 ? MenuLimit : Math.Min(limit, MenuLimit);
        if (!active) limit = limit == 0 ? InactiveLimit : Math.Min(limit, InactiveLimit);
        return limit;
    }

    /// <summary>Waits until the next frame is due. The time a frame takes itself does not add to the distance.</summary>
    internal void Wait(int framesPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(framesPerSecond);
        long now = _timestamp();
        if (framesPerSecond != _limit)
        {
            _limit = framesPerSecond;
            _next = now;
        }
        if (framesPerSecond == 0) return;
        long interval = _frequency / framesPerSecond;
        // After a slow frame the next one starts at once, but lost frames are not made up for.
        if (now - _next > interval) _next = now;
        while (now < _next)
        {
            TimeSpan rest = TimeSpan.FromSeconds((_next - now) / (double)_frequency);
            if (rest > ActiveWait) _sleep(rest - ActiveWait);
            else Thread.SpinWait(20);
            now = _timestamp();
        }
        _next += interval;
    }

    public void Dispose() => _timer?.Dispose();
}
