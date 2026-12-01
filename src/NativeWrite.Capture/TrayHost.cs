using System.Runtime.InteropServices;
using NativeWrite.Core.Settings;
using static NativeWrite.Capture.Native;

namespace NativeWrite.Capture;

/// <summary>
/// Resident tray companion. Idle cost: one hidden window blocked in GetMessage (0% CPU).
/// Tracks the last real foreground window so that clicking the taskbar or tray (which makes
/// the taskbar the foreground window) still captures the display the user was looking at.
/// </summary>
internal static unsafe class TrayHost
{
    public const string WindowClass = NativeWrite.Ipc.CaptureMessages.HostWindowClass;
    public const uint WM_CAPTURE_REQUEST = NativeWrite.Ipc.CaptureMessages.CaptureRequest;   // wParam = CaptureMode + 1 (0 = default), lParam = flags
    private const uint WM_TRAY = WM_APP + 1;
    private const int HotkeyId = 1;
    private const int CmdDisplay = 100, CmdWindow = 101, CmdRegion = 102, CmdAll = 103, CmdOpen = 110, CmdExit = 111, CmdSaveImage = 120, CmdClipboard = 121, CmdFloating = 130;

    private static nint _hwnd, _hook, _icon;
    private static nint _lastForeground;
    private static AppPreferences _prefs = new();

    public static int Run()
    {
        _prefs = Program.LoadPreferences();
        fixed (char* cls = WindowClass)
        {
            var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = GetModuleHandle(0), lpszClassName = cls };
            RegisterClassEx(ref wc);
        }
        _hwnd = CreateWindowEx(WS_EX_TOOLWINDOW, WindowClass, "NativeWrite Capture", 0, 0, 0, 0, 0, 0, 0, GetModuleHandle(0), 0);
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, &OnForeground, 0, 0, WINEVENT_OUTOFCONTEXT);
        var fg = GetForegroundWindow();
        if (!CaptureEngine.IsIgnorable(fg)) _lastForeground = fg;
        AddTrayIcon();
        RegisterHotkey();
        if (NativeWrite.Ipc.CaptureButtonState.Load().Visible) ShowFloatingButton();

        while (GetMessage(out var msg, 0, 0, 0) > 0)
        {
            TranslateMessage(msg);
            DispatchMessage(msg);
        }

        FloatingButton.Hide();
        RemoveTrayIcon();
        UnregisterHotKey(_hwnd, HotkeyId);
        if (_hook != 0) UnhookWinEvent(_hook);
        return 0;
    }

    private static void AddTrayIcon()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "NativeWriteCapture.ico");
        _icon = File.Exists(path) ? LoadImage(0, path, IMAGE_ICON, 0, 0, LR_LOADFROMFILE | LR_DEFAULTSIZE) : 0;
        var data = new NOTIFYICONDATAW { cbSize = (uint)sizeof(NOTIFYICONDATAW), hWnd = _hwnd, uID = 1, uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP, uCallbackMessage = WM_TRAY, hIcon = _icon };
        var tip = $"NativeWrite Capture — click to capture ({_prefs.CaptureHotkey})";
        for (int i = 0; i < tip.Length && i < 127; i++) data.szTip[i] = tip[i];
        Shell_NotifyIcon(NIM_ADD, ref data);
        data.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIcon(NIM_SETVERSION, ref data);
    }

    private static void RemoveTrayIcon()
    {
        var data = new NOTIFYICONDATAW { cbSize = (uint)sizeof(NOTIFYICONDATAW), hWnd = _hwnd, uID = 1 };
        Shell_NotifyIcon(NIM_DELETE, ref data);
    }

    private static void RegisterHotkey()
    {
        if (!Hotkey.TryParse(_prefs.CaptureHotkey, out uint mods, out uint vk)) return;
        if (!RegisterHotKey(_hwnd, HotkeyId, mods | MOD_NOREPEAT, vk))
            Program.Trace($"Hotkey {_prefs.CaptureHotkey} is already used by another application.");
    }

    [UnmanagedCallersOnly]
    private static void OnForeground(nint hook, uint evt, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (!CaptureEngine.IsIgnorable(hwnd)) _lastForeground = hwnd;
        // A newly activated window (e.g. a slide show starting) may be topmost too: stay above it.
        FloatingButton.BringToTop();
    }

    private static void DoCapture(CaptureMode? mode, NativeWrite.Ipc.CaptureRequestFlags flags)
    {
        _prefs = Program.LoadPreferences(); // pick up settings changed in the app
        Program.CaptureAndDeliver(mode ?? _prefs.DefaultCaptureMode, _lastForeground, flags);
    }

    private static void ShowFloatingButton() =>
        FloatingButton.Show(
            // The button never takes focus, so the window under it is still the one being captured.
            () => DoCapture(null, NativeWrite.Ipc.CaptureRequestFlags.None),
            p => ShowMenu(p, fromButton: true));

    private static void SetFloating(bool on)
    {
        var st = NativeWrite.Ipc.CaptureButtonState.Load();
        (st with { Visible = on }).Save();
        if (on) ShowFloatingButton(); else FloatingButton.Hide();
    }

    private static void ShowMenu() { GetCursorPos(out var pt); ShowMenu(pt, fromButton: false); }

    private static void ShowMenu(POINT pt, bool fromButton)
    {
        nint menu = CreatePopupMenu();
        AppendMenu(menu, MF_STRING, CmdDisplay, "Capture current display");
        AppendMenu(menu, MF_STRING, CmdWindow, "Capture active window");
        AppendMenu(menu, MF_STRING, CmdRegion, "Capture a region…");
        AppendMenu(menu, MF_STRING, CmdAll, "Capture all displays");
        AppendMenu(menu, MF_SEPARATOR, 0, null);
        AppendMenu(menu, MF_STRING, CmdSaveImage, "Save screenshot as image (Pictures)");
        AppendMenu(menu, MF_STRING, CmdClipboard, "Copy screenshot to clipboard");
        AppendMenu(menu, MF_SEPARATOR, 0, null);
        AppendMenu(menu, FloatingButton.IsVisible ? MF_STRING | MF_CHECKED : MF_STRING, CmdFloating,
            fromButton ? "Hide this button" : "Floating capture button (works over full-screen slide shows)");
        AppendMenu(menu, MF_STRING, CmdOpen, "Open NativeWrite");
        AppendMenu(menu, MF_STRING, CmdExit, "Exit NativeWrite Capture");
        SetForegroundWindow(_hwnd); // documented requirement so the menu dismisses correctly
        int cmd = TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, pt.X, pt.Y, 0, _hwnd, 0);
        DestroyMenu(menu);
        switch (cmd)
        {
            // The menu itself took the foreground: FromClick gives it back to the user's window first.
            case CmdDisplay: DoCapture(CaptureMode.CurrentDisplay, Click); break;
            case CmdWindow: DoCapture(CaptureMode.ActiveWindow, Click); break;
            case CmdRegion: DoCapture(CaptureMode.Region, Click); break;
            case CmdAll: DoCapture(CaptureMode.AllDisplays, Click); break;
            case CmdSaveImage: Program.CaptureOnly(_prefs.DefaultCaptureMode, _lastForeground, toClipboard: false, _hwnd, Click); break;
            case CmdClipboard: Program.CaptureOnly(_prefs.DefaultCaptureMode, _lastForeground, toClipboard: true, _hwnd, Click); break;
            case CmdFloating: SetFloating(!FloatingButton.IsVisible); break;
            case CmdOpen: Program.OpenApp(); break;
            case CmdExit: PostQuitMessage(0); break;
        }
    }

    private const NativeWrite.Ipc.CaptureRequestFlags Click = NativeWrite.Ipc.CaptureRequestFlags.FromClick;

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            switch (msg)
            {
                case WM_TRAY:
                {
                    uint evt = (uint)(lParam & 0xFFFF);
                    if (evt is WM_LBUTTONUP or 0x0400 /* NIN_SELECT */) DoCapture(null, Click);
                    else if (evt is WM_RBUTTONUP or WM_CONTEXTMENU) ShowMenu();
                    return 0;
                }
                case WM_HOTKEY:
                    // The foreground window is still the app the user is working in.
                    var fg = GetForegroundWindow();
                    if (!CaptureEngine.IsIgnorable(fg)) _lastForeground = fg;
                    DoCapture(null, NativeWrite.Ipc.CaptureRequestFlags.None);
                    return 0;
                case WM_CAPTURE_REQUEST:
                    DoCapture(wParam == 0 ? null : (CaptureMode)(wParam - 1), (NativeWrite.Ipc.CaptureRequestFlags)(int)lParam);
                    return 0;
                case NativeWrite.Ipc.CaptureMessages.SetFloatingButton:
                    SetFloating(wParam != 0);
                    return 0;
                case WM_DESTROY:
                    PostQuitMessage(0);
                    return 0;
            }
        }
        catch (Exception ex) { Program.Trace("Tray error: " + ex); }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }
}

/// <summary>Parses shortcuts like "Ctrl+Alt+S" or "Ctrl+Shift+F9".</summary>
internal static class Hotkey
{
    public static bool TryParse(string? text, out uint mods, out uint vk)
    {
        mods = 0; vk = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToUpperInvariant())
            {
                case "CTRL": case "CONTROL": mods |= Native.MOD_CONTROL; break;
                case "ALT": mods |= Native.MOD_ALT; break;
                case "SHIFT": mods |= Native.MOD_SHIFT; break;
                case "WIN": mods |= Native.MOD_WIN; break;
                case var k when k.Length == 1 && char.IsAsciiLetterOrDigit(k[0]): vk = k[0]; break;
                case var f when f.StartsWith('F') && int.TryParse(f[1..], out int n) && n is >= 1 and <= 24: vk = (uint)(0x70 + n - 1); break;
                case "PRINTSCREEN": case "PRTSC": vk = 0x2C; break;
                default: return false;
            }
        }
        return vk != 0;
    }
}
