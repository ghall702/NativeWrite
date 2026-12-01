using System.Diagnostics;
using static NativeWrite.Capture.Native;

namespace NativeWrite.Capture;

/// <summary>
/// Waits until the screen shows what the user was looking at before it is grabbed: the taskbar's
/// pressed button, the hidden-icons flyout, Start/search and NativeWrite's own minimise animation
/// otherwise end up in the screenshot when the capture is triggered by a click.
/// Keyboard-shortcut captures don't wait (nothing transient is on screen).
/// </summary>
internal static unsafe class ScreenSettle
{
    private const int MaxWaitMs = 1200;

    // Shell surfaces that appear because of the click itself and close on their own.
    private static readonly HashSet<string> Transient = new(StringComparer.OrdinalIgnoreCase)
    {
        "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland", "XamlExplorerHostIslandWindow",
        "Windows.UI.Core.CoreWindow", "TaskListThumbnailWnd", "ForegroundStaging", "MultitaskingViewFrame",
    };

    public static void Wait(NativeWrite.Ipc.CaptureRequestFlags flags, nint userWindow)
    {
        if (flags == NativeWrite.Ipc.CaptureRequestFlags.None) { DwmFlush(); return; }
        var sw = Stopwatch.StartNew();

        // A click on the taskbar/tray leaves the shell in front: give the foreground back to the
        // window the user was working in, which also closes the tray flyout / Start.
        var fg = GetForegroundWindow();
        if (flags.HasFlag(NativeWrite.Ipc.CaptureRequestFlags.FromClick) && (IsTransient(fg) || IsOurs(fg))
            && userWindow != 0 && !CaptureEngine.IsIgnorable(userWindow))
            SetForegroundWindow(userWindow);

        long appGoneAt = -1;
        while (sw.ElapsedMilliseconds < MaxWaitMs)
        {
            bool busy = IsTransient(GetForegroundWindow());
            if (flags.HasFlag(NativeWrite.Ipc.CaptureRequestFlags.AppHiding))
            {
                if (AppWindowVisible()) { busy = true; appGoneAt = -1; }
                else if (appGoneAt < 0) appGoneAt = sw.ElapsedMilliseconds;
                // Minimised windows keep animating towards the taskbar for a moment.
                if (appGoneAt >= 0 && sw.ElapsedMilliseconds - appGoneAt < 260) busy = true;
            }
            // The taskbar button's pressed/launch animation.
            if (flags.HasFlag(NativeWrite.Ipc.CaptureRequestFlags.FromClick) && sw.ElapsedMilliseconds < 180) busy = true;
            if (!busy) break;
            Thread.Sleep(15);
        }
        DwmFlush(); // make sure the frame we grab is the one DWM has composed after all of that
        DwmFlush();
        Program.Trace($"Screen settled after {sw.ElapsedMilliseconds} ms ({flags})");
    }

    private static bool IsOurs(nint hwnd)
    {
        if (hwnd == 0) return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    private static bool IsTransient(nint hwnd) => hwnd != 0 && Transient.Contains(ClassName(hwnd));

    private static HashSet<uint>? _appPids;
    private static bool _appVisible;

    /// <summary>True while any NativeWrite.exe window is still on screen (not minimised/hidden).</summary>
    private static bool AppWindowVisible()
    {
        _appPids = Process.GetProcessesByName("NativeWrite").Select(p => (uint)p.Id).ToHashSet();
        if (_appPids.Count == 0) return false;
        _appVisible = false;
        EnumWindows(&Enum, 0);
        return _appVisible;
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static int Enum(nint hwnd, nint l)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (_appPids!.Contains(pid) && IsWindowVisible(hwnd) && !IsIconic(hwnd) && GetWindowRect(hwnd, out var r) && r.Width > 50 && r.Height > 50)
        {
            _appVisible = true;
            return 0;
        }
        return 1;
    }
}
