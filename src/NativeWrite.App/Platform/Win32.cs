using System.Runtime.InteropServices;

namespace NativeWrite.App.Platform;

/// <summary>Documented Win32 APIs used by the app (user32 / shcore).</summary>
internal static partial class Win32
{
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetForegroundWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ShowWindow(nint hwnd, int cmd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsIconic(nint hwnd);

    public const int SW_RESTORE = 9;

    [LibraryImport("user32.dll")]
    public static partial int GetSystemMetrics(int index);
    public const int SM_DIGITIZER = 94;
    public const int SM_MAXIMUMTOUCHES = 95;
    public const int NID_INTEGRATED_TOUCH = 0x01, NID_EXTERNAL_TOUCH = 0x02, NID_INTEGRATED_PEN = 0x04, NID_EXTERNAL_PEN = 0x08, NID_READY = 0x80;

    // Pointer devices (Windows 8+).
    public enum POINTER_DEVICE_TYPE : uint { INTEGRATED_PEN = 1, EXTERNAL_PEN = 2, TOUCH = 3, TOUCH_PAD = 4 }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct POINTER_DEVICE_INFO
    {
        public uint displayOrientation;
        public nint device;
        public POINTER_DEVICE_TYPE pointerDeviceType;
        public nint monitor;
        public uint startingCursorId;
        public ushort maxActiveContacts;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 520)] public string productString;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetPointerDevices(ref uint count, [Out] POINTER_DEVICE_INFO[]? devices);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);

    [LibraryImport("shcore.dll")]
    public static partial int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);
    public const int MDT_RAW_DPI = 2;
}
