using System.Diagnostics;
using System.Runtime.InteropServices;
using NativeWrite.Core.Imaging;
using NativeWrite.Core.Settings;
using static NativeWrite.Capture.Native;

namespace NativeWrite.Capture;

/// <summary>A capture in physical pixels; X/Y = its top-left on the virtual screen.</summary>
internal sealed record CapturedImage(byte[] Bgra, int Width, int Height, int Dpi, CaptureMode Mode, int X = 0, int Y = 0);

/// <summary>
/// Captures screen content with GDI BitBlt from the DWM-composed desktop. The process is
/// per-monitor-v2 DPI aware, so every rectangle is in physical pixels: mixed DPI, rotated
/// displays and 4K panels capture at native resolution. Windows that opt out of capture
/// (protected/DRM content, WDA_EXCLUDEFROMCAPTURE) appear black, respecting their restriction.
/// </summary>
internal static unsafe class CaptureEngine
{
    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland",
        "XamlExplorerHostIslandWindow", "Windows.UI.Core.CoreWindow", "TaskListThumbnailWnd", "NativeWriteCaptureHost",
        "NativeWriteRegionOverlay", "ForegroundStaging", "MultitaskingViewFrame",
    };

    /// <summary>True for windows that should never be the capture target (taskbar, tray, our own).</summary>
    public static bool IsIgnorable(nint hwnd)
    {
        if (hwnd == 0 || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == (uint)Environment.ProcessId) return true;
        return ShellClasses.Contains(ClassName(hwnd));
    }

    public static CapturedImage? Capture(CaptureMode mode, nint preferredWindow)
    {
        nint target = !IsIgnorable(preferredWindow) ? preferredWindow : GetForegroundWindow();
        if (IsIgnorable(target)) target = 0;

        RECT rect;
        nint monitor;
        switch (mode)
        {
            case CaptureMode.AllDisplays:
                rect = VirtualScreen();
                monitor = MonitorFromWindow(target, MONITOR_DEFAULTTONEAREST);
                break;
            case CaptureMode.ActiveWindow when target != 0 && DwmGetWindowAttribute(target, DWMWA_EXTENDED_FRAME_BOUNDS, out var wr, sizeof(RECT)) == 0:
                rect = Intersect(wr, VirtualScreen());
                monitor = MonitorFromWindow(target, MONITOR_DEFAULTTONEAREST);
                break;
            case CaptureMode.Region:
            {
                var all = VirtualScreen();
                var full = Grab(all);
                var sel = RegionSelector.Select(full, all);
                if (sel is null) return null;
                var r = sel.Value;
                return Crop(full, all, r, mode, Dpi(MonitorFromPoint(new POINT { X = r.Left + r.Width / 2, Y = r.Top + r.Height / 2 }, MONITOR_DEFAULTTONEAREST)));
            }
            default:
            {
                // Display containing the active application; fall back to the display under the pointer.
                if (target != 0) monitor = MonitorFromWindow(target, MONITOR_DEFAULTTONEAREST);
                else { GetCursorPos(out var pt); monitor = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST); }
                var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
                GetMonitorInfo(monitor, ref mi);
                rect = mi.rcMonitor;
                mode = CaptureMode.CurrentDisplay;
                break;
            }
        }
        if (rect.Width <= 0 || rect.Height <= 0) return null;
        var bmp = Grab(rect);
        return new CapturedImage(bmp, rect.Width, rect.Height, Dpi(monitor), mode, rect.Left, rect.Top);
    }

    public static RECT VirtualScreen() => new()
    {
        Left = GetSystemMetrics(SM_XVIRTUALSCREEN), Top = GetSystemMetrics(SM_YVIRTUALSCREEN),
        Right = GetSystemMetrics(SM_XVIRTUALSCREEN) + GetSystemMetrics(SM_CXVIRTUALSCREEN),
        Bottom = GetSystemMetrics(SM_YVIRTUALSCREEN) + GetSystemMetrics(SM_CYVIRTUALSCREEN),
    };

    private static RECT Intersect(RECT a, RECT b) => new()
    {
        Left = Math.Max(a.Left, b.Left), Top = Math.Max(a.Top, b.Top), Right = Math.Min(a.Right, b.Right), Bottom = Math.Min(a.Bottom, b.Bottom),
    };

    private static int Dpi(nint monitor) => monitor != 0 && GetDpiForMonitor(monitor, 0, out uint dx, out _) == 0 ? (int)dx : 96;

    /// <summary>Copies a screen rectangle into a top-down BGRA buffer.</summary>
    public static byte[] Grab(RECT r)
    {
        int w = r.Width, h = r.Height;
        nint screen = GetDC(0);
        nint mem = CreateCompatibleDC(screen);
        var bi = new BITMAPINFOHEADER { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        nint dib = CreateDIBSection(screen, bi, 0, out nint bits, 0, 0);
        nint old = SelectObject(mem, dib);
        try
        {
            BitBlt(mem, 0, 0, w, h, screen, r.Left, r.Top, SRCCOPY | CAPTUREBLT);
            var buf = new byte[w * h * 4];
            Marshal.Copy(bits, buf, 0, buf.Length);
            return buf;
        }
        finally
        {
            SelectObject(mem, old);
            DeleteObject(dib);
            DeleteDC(mem);
            ReleaseDC(0, screen);
        }
    }

    private static CapturedImage Crop(byte[] src, RECT srcRect, RECT r, CaptureMode mode, int dpi)
    {
        int sw = srcRect.Width;
        int x0 = r.Left - srcRect.Left, y0 = r.Top - srcRect.Top;
        var dst = new byte[r.Width * r.Height * 4];
        for (int y = 0; y < r.Height; y++)
            Buffer.BlockCopy(src, ((y0 + y) * sw + x0) * 4, dst, y * r.Width * 4, r.Width * 4);
        return new CapturedImage(dst, r.Width, r.Height, dpi, mode, r.Left, r.Top);
    }

    /// <summary>Encodes to PNG in the per-user inbox. Returns the file path.</summary>
    public static string SaveToInbox(CapturedImage img)
    {
        var sw = Stopwatch.StartNew();
        var path = Path.Combine(NativeWrite.Ipc.IpcPaths.CaptureInbox, $"capture-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            PngEncoder.EncodeBgra(fs, img.Bgra, img.Width, img.Height, img.Width * 4);
        File.Move(tmp, path);
        Program.Trace($"Encoded {img.Width}x{img.Height} PNG in {sw.ElapsedMilliseconds} ms");
        return path;
    }

    /// <summary>Saves a capture as a PNG in Pictures\NativeWrite Screenshots (no annotation step).</summary>
    public static string SaveToPictures(CapturedImage img)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "NativeWrite Screenshots");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"Screenshot {DateTime.Now:yyyy-MM-dd HHmmss}.png");
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(dir, $"Screenshot {DateTime.Now:yyyy-MM-dd HHmmss} ({i}).png");
        using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            PngEncoder.EncodeBgra(fs, img.Bgra, img.Width, img.Height, img.Width * 4);
        return path;
    }

    /// <summary>Puts a capture on the clipboard as a 32-bit bottom-up DIB.</summary>
    public static bool CopyToClipboard(CapturedImage img, nint owner)
    {
        int stride = img.Width * 4, size = 40 + stride * img.Height;
        nint mem = Native.GlobalAlloc(Native.GMEM_MOVEABLE, (nuint)size);
        if (mem == 0) return false;
        byte* p = (byte*)Native.GlobalLock(mem);
        var h = (int*)p;
        h[0] = 40; h[1] = img.Width; h[2] = img.Height; // positive height = bottom-up
        ((ushort*)p)[6] = 1; ((ushort*)p)[7] = 32;
        h[4] = 0; h[5] = stride * img.Height; h[6] = h[7] = 2835; h[8] = h[9] = 0;
        fixed (byte* src = img.Bgra)
            for (int y = 0; y < img.Height; y++)
            {
                byte* row = p + 40 + (long)(img.Height - 1 - y) * stride;
                Buffer.MemoryCopy(src + (long)y * stride, row, stride, stride);
                for (int x = 0; x < img.Width; x++) row[x * 4 + 3] = 255; // opaque
            }
        Native.GlobalUnlock(mem);
        if (!Native.OpenClipboard(owner)) { Native.GlobalFree(mem); return false; }
        Native.EmptyClipboard();
        bool ok = Native.SetClipboardData(Native.CF_DIB, mem) != 0;
        Native.CloseClipboard();
        if (!ok) Native.GlobalFree(mem);
        return ok;
    }
}
