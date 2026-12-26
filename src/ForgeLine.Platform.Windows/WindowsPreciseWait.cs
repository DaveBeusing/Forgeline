using Microsoft.Win32.SafeHandles;

namespace ForgeLine.Platform.Windows;

/// <summary>Sleeps for less than the usual 15.6 ms of the system clock. Belongs to one thread.</summary>
public sealed class WindowsPreciseWait : IDisposable
{
    private readonly Timer? _timer;

    public WindowsPreciseWait()
    {
        nint handle = WindowsNative.CreateWaitableTimer(0, 0, WindowsNative.CreateWaitableTimerHighResolution,
            WindowsNative.TimerModifyState | WindowsNative.Synchronize);
        if (handle != 0) _timer = new(handle);
    }

    public void Wait(TimeSpan time)
    {
        if (time <= TimeSpan.Zero) return;
        // Negative values are relative, in steps of 100 ns.
        long due = -time.Ticks;
        if (_timer is null || WindowsNative.SetWaitableTimer(_timer.SafeWaitHandle, in due, 0, 0, 0, 0) == 0) Thread.Sleep(time);
        else _timer.WaitOne();
    }

    public void Dispose() => _timer?.Dispose();

    private sealed class Timer : WaitHandle
    {
        internal Timer(nint handle) => SafeWaitHandle = new SafeWaitHandle(handle, ownsHandle: true);
    }
}
