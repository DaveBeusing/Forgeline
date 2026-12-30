using System.Runtime.InteropServices;

namespace ForgeLine.Platform.Windows;

public static partial class WindowsDisplay
{
    private const int CurrentSettings = -1, SettingsSize = 220, FrequencyOffset = 184, NameOffset = 40, InfoSize = 104;

    /// <summary>Pictures per second of the display that shows most of a window. Zero if Windows does not tell.</summary>
    public static unsafe int RefreshRate(nint window)
    {
        nint monitor = WindowsNative.MonitorFromWindow(window, WindowsNative.MonitorDefaultToNearest);
        if (monitor == 0) return 0;
        // MONITORINFOEXW, whose end is the name that the next call asks for.
        byte* info = stackalloc byte[InfoSize];
        new Span<byte>(info, InfoSize).Clear();
        *(int*)info = InfoSize;
        // DEVMODEW
        byte* settings = stackalloc byte[SettingsSize];
        new Span<byte>(settings, SettingsSize).Clear();
        *(ushort*)(settings + 68) = SettingsSize;
        if (GetMonitorInfo(monitor, info) == 0 || EnumDisplaySettings((char*)(info + NameOffset), CurrentSettings, settings) == 0) return 0;
        int rate = *(int*)(settings + FrequencyOffset);
        // Zero and one stand for the default of the hardware.
        return rate > 1 ? rate : 0;
    }

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static unsafe partial int GetMonitorInfo(nint monitor, byte* info);

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplaySettingsW")]
    private static unsafe partial int EnumDisplaySettings(char* device, int mode, byte* settings);
}
