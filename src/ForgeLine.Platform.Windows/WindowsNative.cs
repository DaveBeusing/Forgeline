using System.Runtime.InteropServices;

namespace ForgeLine.Platform.Windows;

internal static partial class WindowsNative
{
    internal const uint WmMouseLeave = 0x02A3;
    internal const uint TmeLeave = 0x00000002;
    internal static readonly uint MouseTrackingSize = (uint)Marshal.SizeOf<MouseTracking>();

    [StructLayout(LayoutKind.Sequential)]
    internal struct MouseTracking
    {
        internal uint Size;
        internal uint Flags;
        internal nint Window;
        internal uint HoverTime;
    }

    [LibraryImport("user32.dll", EntryPoint = "TrackMouseEvent", SetLastError = true)]
    internal static partial int TrackMouseEvent(ref MouseTracking tracking);

    internal const uint CsHorizontalRedraw = 0x0002;
    internal const uint CsVerticalRedraw = 0x0001;

    internal const int BlackBrush = 4;

    internal const uint CreateWaitableTimerHighResolution = 2;
    internal const uint TimerModifyState = 2;
    internal const uint Synchronize = 0x00100000;
    [LibraryImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", SetLastError = true)]
    internal static partial nint CreateWaitableTimer(nint attributes, nint name, uint flags, uint access);
    [LibraryImport("kernel32.dll", EntryPoint = "SetWaitableTimer", SetLastError = true)]
    internal static partial int SetWaitableTimer(Microsoft.Win32.SafeHandles.SafeWaitHandle timer, in long due, int period, nint completion, nint argument, int resume);

    [LibraryImport("gdi32.dll")]
    internal static partial nint GetStockObject(int objectIndex);

    [LibraryImport("dwmapi.dll")]
    internal static partial int DwmSetWindowAttribute(nint window, uint attribute, ref int value, uint size);
    internal const int CursorArrow = 32512;
    internal const int CurrentWindowPosition = unchecked((int)0x80000000);

    internal const int GwlStyle = -16;
    internal const int GwlpUserData = -21;

    internal const uint MonitorDefaultToNull = 0x00000000;
    internal const uint MonitorDefaultToNearest = 0x00000002;

    internal const uint MwmoInputAvailable = 0x0004;
    internal const uint PmRemove = 0x0001;
    internal const uint QsAllInput = 0x04FF;

    internal const int SizeMinimized = 1;

    internal const uint SwpNoActivate = 0x0010;
    internal const uint SwpNoZOrder = 0x0004;
    internal const uint SwpFrameChanged = 0x0020;
    internal const uint SwpShowWindow = 0x0040;

    internal const int SwShow = 5;

    internal const int Vk0 = 0x30;
    internal const int Vk1 = 0x31;
    internal const int Vk2 = 0x32;
    internal const int Vk3 = 0x33;
    internal const int Vk4 = 0x34;
    internal const int Vk5 = 0x35;
    internal const int Vk6 = 0x36;
    internal const int Vk7 = 0x37;
    internal const int Vk8 = 0x38;
    internal const int Vk9 = 0x39;
    internal const int VkA = 0x41;
    internal const int VkB = 0x42;
    internal const int VkC = 0x43;
    internal const int VkD = 0x44;
    internal const int VkE = 0x45;
    internal const int VkEnter = 0x0D;
    internal const int VkEscape = 0x1B;
    internal const int VkTab = 0x09;
    internal const int VkF = 0x46;
    internal const int VkH = 0x48;
    internal const int VkK = 0x4B;
    internal const int VkL = 0x4C;
    internal const int VkM = 0x4D;
    internal const int VkP = 0x50;
    internal const int VkT = 0x54;
    internal const int VkU = 0x55;
    internal const int VkY = 0x59;
    internal const int VkF1 = 0x70;
    internal const int VkF2 = 0x71;
    internal const int VkF3 = 0x72;
    internal const int VkF4 = 0x73;
    internal const int VkF5 = 0x74;
    internal const int VkF6 = 0x75;
    internal const int VkF7 = 0x76;
    internal const int VkF8 = 0x77;
    internal const int VkF9 = 0x78;
    internal const int VkF10 = 0x79;
    internal const int VkF11 = 0x7A;
    internal const int VkF12 = 0x7B;
    internal const int VkLeft = 0x25;
    internal const int VkLControl = 0xA2;
    internal const int VkLShift = 0xA0;
    internal const int VkQ = 0x51;
    internal const int VkR = 0x52;
    internal const int VkRight = 0x27;
    internal const int VkRControl = 0xA3;
    internal const int VkRShift = 0xA1;
    internal const int VkS = 0x53;
    internal const int VkSpace = 0x20;
    internal const int VkHome = 0x24;
    internal const int VkUp = 0x26;
    internal const int VkDown = 0x28;
    internal const int VkW = 0x57;

    internal const uint WaitFailed = 0xFFFFFFFF;

    internal const uint WmClose = 0x0010;
    internal const uint WmPaint = 0x000F;
    internal const uint WmSetIcon = 0x0080;

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    internal static partial nint SendMessage(nint window, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    internal static partial int GetSystemMetricsForDpi(int index, uint dpi);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial nint CreateIconFromResourceEx(byte[] bytes, uint length, int icon, uint version,
        int width, int height, uint flags);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial int DestroyIcon(nint icon);

    [LibraryImport("user32.dll")]
    internal static partial nint SetCursor(nint cursor);

    [LibraryImport("user32.dll")]
    internal static partial int DestroyCursor(nint cursor);
    internal const uint WmEraseBackground = 0x0014;

    [LibraryImport("user32.dll")]
    internal static partial int InvalidateRect(nint window, nint rect, int erase);
    internal const uint WmDestroy = 0x0002;
    internal const uint WmDpiChanged = 0x02E0;
    internal const uint WmKeyDown = 0x0100;
    internal const uint WmKeyUp = 0x0101;
    internal const uint WmSysKeyDown = 0x0104;
    internal const uint WmSysKeyUp = 0x0105;
    internal const uint WmKillFocus = 0x0008;
    internal const uint WmLButtonDown = 0x0201;
    internal const uint WmLButtonUp = 0x0202;
    internal const uint WmMButtonDown = 0x0207;
    internal const uint WmMButtonUp = 0x0208;
    internal const uint WmMouseMove = 0x0200;
    internal const uint WmMouseWheel = 0x020A;
    internal const uint WmNcCreate = 0x0081;
    internal const uint WmNcDestroy = 0x0082;
    internal const uint WmQuit = 0x0012;
    internal const uint WmRButtonDown = 0x0204;
    internal const uint WmRButtonUp = 0x0205;
    internal const uint WmSetFocus = 0x0007;
    internal const uint WmSize = 0x0005;
    internal const uint WmXButtonDown = 0x020B;
    internal const uint WmXButtonUp = 0x020C;

    internal const uint WsCaption = 0x00C00000;
    internal const uint WsMaximizeBox = 0x00010000;
    internal const uint WsMinimizeBox = 0x00020000;
    internal const uint WsPopup = 0x80000000;
    internal const uint WsVisible = 0x10000000;
    internal const uint WsSysMenu = 0x00080000;
    internal const uint WsThickFrame = 0x00040000;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate nint WindowProcedure(nint windowHandle, uint message, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowClassEx
    {
        internal uint Size;
        internal uint Style;
        internal nint WindowProcedure;
        internal int ClassExtra;
        internal int WindowExtra;
        internal nint Instance;
        internal nint Icon;
        internal nint Cursor;
        internal nint BackgroundBrush;
        internal nint MenuName;
        internal nint ClassName;
        internal nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;

        internal readonly int Width => Right - Left;

        internal readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePoint
    {
        internal int X;
        internal int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeMessage
    {
        internal nint WindowHandle;
        internal uint Message;
        internal nuint WParam;
        internal nint LParam;
        internal uint Time;
        internal NativePoint Point;
        internal uint Private;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CreateStruct
    {
        internal nint CreateParameters;
        internal nint Instance;
        internal nint Menu;
        internal nint Parent;
        internal int Height;
        internal int Width;
        internal int Y;
        internal int X;
        internal int Style;
        internal nint Name;
        internal nint ClassName;
        internal uint ExtendedStyle;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MonitorInfo
    {
        internal uint Size;
        internal NativeRect Monitor;
        internal NativeRect Work;
        internal uint Flags;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint GetModuleHandle(string? moduleName);

    [LibraryImport("user32.dll", EntryPoint = "AdjustWindowRectExForDpi", SetLastError = true)]
    internal static partial int AdjustWindowRectExForDpi(
        ref NativeRect rect,
        uint style,
        int hasMenu,
        uint extendedStyle,
        uint dpi);

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint CreateWindowEx(
        uint extendedStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        nint parent,
        nint menu,
        nint instance,
        nint createParameters);

    [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")]
    internal static partial nint DefWindowProc(nint windowHandle, uint message, nuint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "DestroyWindow", SetLastError = true)]
    internal static partial int DestroyWindow(nint windowHandle);

    [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW")]
    internal static partial nint DispatchMessage(ref NativeMessage message);

    [LibraryImport("user32.dll", EntryPoint = "GetClientRect", SetLastError = true)]
    internal static partial int GetClientRect(nint windowHandle, out NativeRect rect);

    [LibraryImport("user32.dll", EntryPoint = "GetDpiForSystem")]
    internal static partial uint GetDpiForSystem();

    [LibraryImport("user32.dll", EntryPoint = "GetDpiForWindow")]
    internal static partial uint GetDpiForWindow(nint windowHandle);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    internal static partial int GetMonitorInfo(nint monitor, ref MonitorInfo monitorInfo);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    internal static partial nint GetWindowLongPtr(nint windowHandle, int index);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowRect", SetLastError = true)]
    internal static partial int GetWindowRect(nint windowHandle, out NativeRect rect);

    [LibraryImport("user32.dll", EntryPoint = "LoadCursorW", SetLastError = true)]
    internal static partial nint LoadCursor(nint instance, nint cursorName);

    [LibraryImport("user32.dll", EntryPoint = "MonitorFromRect")]
    internal static partial nint MonitorFromRect(ref NativeRect rect, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "MonitorFromWindow")]
    internal static partial nint MonitorFromWindow(nint windowHandle, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "MsgWaitForMultipleObjectsEx", SetLastError = true)]
    internal static partial uint MsgWaitForMultipleObjectsEx(
        uint count,
        nint handles,
        uint milliseconds,
        uint wakeMask,
        uint flags);

    [LibraryImport("user32.dll", EntryPoint = "PeekMessageW")]
    internal static partial int PeekMessage(
        out NativeMessage message,
        nint windowHandle,
        uint messageFilterMin,
        uint messageFilterMax,
        uint removeMessage);

    [LibraryImport("user32.dll", EntryPoint = "PostQuitMessage")]
    internal static partial void PostQuitMessage(int exitCode);

    [LibraryImport("user32.dll", EntryPoint = "RegisterClassExW", SetLastError = true)]
    internal static partial ushort RegisterClassEx(ref WindowClassEx windowClass);

    [LibraryImport("user32.dll", EntryPoint = "ScreenToClient", SetLastError = true)]
    internal static partial int ScreenToClient(nint windowHandle, ref NativePoint point);

    [LibraryImport("user32.dll")]
    internal static partial int GetCursorPos(out NativePoint point);

    [LibraryImport("user32.dll", EntryPoint = "SetProcessDpiAwarenessContext", SetLastError = true)]
    internal static partial int SetProcessDpiAwarenessContext(nint dpiContext);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    internal static partial nint SetWindowLongPtr(nint windowHandle, int index, nint newValue);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowPos", SetLastError = true)]
    internal static partial int SetWindowPos(
        nint windowHandle,
        nint insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [LibraryImport("user32.dll", EntryPoint = "ShowWindow")]
    internal static partial int ShowWindow(nint windowHandle, int command);

    [LibraryImport("user32.dll", EntryPoint = "TranslateMessage")]
    internal static partial int TranslateMessage(ref NativeMessage message);

    [LibraryImport("user32.dll", EntryPoint = "UpdateWindow", SetLastError = true)]
    internal static partial int UpdateWindow(nint windowHandle);
}
