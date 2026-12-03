using System.Diagnostics;
using NativeWrite.Core.Settings;
using NativeWrite.Ipc;
using static NativeWrite.Capture.Native;

namespace NativeWrite.Capture;

/// <summary>
/// NativeWrite Capture.
///   (no arguments)   one-click capture — the pinned taskbar / Start menu shortcut
///   --tray           resident tray icon + global shortcut (optionally started with Windows)
///   --capture-now [--mode CurrentDisplay|ActiveWindow|Region|AllDisplays] [--after-app-hides]
///   --floating-button on|off   show/hide the floating capture button (starts the tray if needed)
/// The screen is always captured before NativeWrite is asked to come to the foreground.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        bool tray = args.Contains("--tray");
        string? floating = null;
        for (int i = 0; i < args.Length - 1; i++) if (args[i] == "--floating-button") floating = args[i + 1];
        CaptureMode? mode = null;
        int delay = 0;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--mode" && Enum.TryParse<CaptureMode>(args[i + 1], true, out var m)) mode = m;
            if (args[i] == "--delay" && int.TryParse(args[i + 1], out var d)) delay = Math.Clamp(d, 0, 3000);
        }

        using var mutex = new Mutex(true, $@"Local\NativeWrite.Capture.Tray.{Environment.UserName}", out bool firstTray);
        nint trayWindow = FindWindow(TrayHost.WindowClass, null);

        if (args.Contains("--munch-preview"))
        {
            // Settings' "Preview": chomp the current screen without saving or delivering anything.
            Thread.Sleep(350); // let the Settings click settle
            var img = CaptureEngine.Capture(CaptureMode.CurrentDisplay, GetForegroundWindow());
            var pr = LoadPreferences();
            if (img is not null) MunchOverlay.Play(img, pr.MunchColor, pr.MunchSound);
            return 0;
        }

        if (floating is not null)
        {
            bool on = floating.Equals("on", StringComparison.OrdinalIgnoreCase);
            var st = CaptureButtonState.Load();
            (st with { Visible = on }).Save();
            if (trayWindow != 0) { PostMessage(trayWindow, CaptureMessages.SetFloatingButton, on ? 1 : 0, 0); return 0; }
            if (!on || !firstTray) return 0;
            return TrayHost.Run(); // the button lives in the resident companion
        }

        if (tray)
        {
            if (!firstTray || trayWindow != 0) return 0; // already resident
            return TrayHost.Run();
        }

        // Who asked decides how long to wait for the screen to settle (see ScreenSettle):
        //   the app minimising itself (--after-app-hides, or the older --delay) / a click on the
        //   pinned taskbar or Start shortcut (no arguments) / an explicit --capture-now (none).
        var flags = args.Contains("--after-app-hides") || delay > 0 ? CaptureRequestFlags.AppHiding
            : args.Contains("--capture-now") ? CaptureRequestFlags.None : CaptureRequestFlags.FromClick;

        // A resident tray instance knows which window the user was really using: delegate to it.
        if (trayWindow != 0)
        {
            // We were just started by the user, so we may let the companion restore their window.
            GetWindowThreadProcessId(trayWindow, out uint trayPid);
            AllowSetForegroundWindow((int)trayPid);
            PostMessage(trayWindow, CaptureMessages.CaptureRequest, mode is null ? 0 : (nint)mode.Value + 1, (nint)flags);
            return 0;
        }

        var prefs = LoadPreferences();
        CaptureAndDeliver(mode ?? prefs.DefaultCaptureMode, GetForegroundWindow(), flags);
        return 0;
    }

    internal static AppPreferences LoadPreferences()
    {
        try
        {
            var path = IpcPaths.PreferencesFile;
            return File.Exists(path) ? AppPreferences.Deserialize(File.ReadAllText(path)) : new AppPreferences();
        }
        catch { return new AppPreferences(); }
    }

    internal static void CaptureAndDeliver(CaptureMode mode, nint preferredWindow, CaptureRequestFlags flags)
    {
        ScreenSettle.Wait(flags, preferredWindow);
        var sw = Stopwatch.StartNew();
        CapturedImage? img;
        try { using (FloatingButton.HiddenForCapture()) img = CaptureEngine.Capture(mode, preferredWindow); }
        catch (Exception ex) { Trace("Capture failed: " + ex); return; }
        if (img is null) return; // cancelled region selection
        Trace($"Captured {mode} {img.Width}x{img.Height} in {sw.ElapsedMilliseconds} ms");
        var prefs = LoadPreferences();
        if (MunchOverlay.ShouldPlay(prefs))
        {
            // NativeWrite gets the screenshot while the monster chomps (it opens underneath the
            // topmost, non-activating muncher and is revealed as it fades): no added latency.
            var deliver = Task.Run(() => { var p = CaptureEngine.SaveToInbox(img); Deliver(p, img); });
            MunchOverlay.Play(img, prefs.MunchColor, prefs.MunchSound);
            deliver.Wait();
        }
        else Deliver(CaptureEngine.SaveToInbox(img), img);
        Trace($"Delivered after {sw.ElapsedMilliseconds} ms");
    }

    /// <summary>Capture without opening NativeWrite: save a PNG to Pictures or copy to the clipboard.</summary>
    internal static void CaptureOnly(CaptureMode mode, nint preferredWindow, bool toClipboard, nint owner, CaptureRequestFlags flags)
    {
        ScreenSettle.Wait(flags, preferredWindow);
        CapturedImage? img;
        try { using (FloatingButton.HiddenForCapture()) img = CaptureEngine.Capture(mode, preferredWindow); }
        catch (Exception ex) { Trace("Capture failed: " + ex); return; }
        if (img is null) return;
        var prefs = LoadPreferences();
        if (MunchOverlay.ShouldPlay(prefs)) MunchOverlay.Play(img, prefs.MunchColor, prefs.MunchSound);
        try
        {
            if (toClipboard) Trace(CaptureEngine.CopyToClipboard(img, owner) ? "Copied capture to clipboard" : "Clipboard unavailable");
            else Trace("Saved capture to " + CaptureEngine.SaveToPictures(img));
        }
        catch (Exception ex) { Trace("Saving capture failed: " + ex); }
    }

    private static void Deliver(string path, CapturedImage img)
    {
        // Let NativeWrite take the foreground once it has the image.
        AllowSetForegroundWindow(ASFW_ANY);
        var msg = new IpcMessage
        {
            Type = "capture", Path = path, Mode = img.Mode.ToString(), PixelWidth = img.Width, PixelHeight = img.Height,
            Dpi = img.Dpi, CapturedUtc = DateTime.UtcNow,
        };
        bool delivered = IpcClient.SendAsync(msg, 400).GetAwaiter().GetResult();
        if (!delivered) StartApp($"--capture \"{path}\" --mode {img.Mode}");
    }

    internal static void OpenApp()
    {
        AllowSetForegroundWindow(ASFW_ANY);
        if (!IpcClient.SendAsync(new IpcMessage { Type = "activate" }, 300).GetAwaiter().GetResult()) StartApp("");
    }

    private static void StartApp(string args)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "NativeWrite.exe");
        try { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory }); }
        catch (Exception ex) { Trace($"Could not start {exe}: {ex.Message}"); }
    }

    internal static void Trace(string message)
    {
        try
        {
            var dir = Path.Combine(IpcPaths.AppData, "Logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, $"capture-{DateTime.Now:yyyyMMdd}.log"), $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch { }
    }
}
