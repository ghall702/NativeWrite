using System.Diagnostics;
using Microsoft.Win32;

namespace NativeWrite.App.Platform;

internal static class ShellIntegration
{
    public static string CaptureExePath => Path.Combine(AppContext.BaseDirectory, "NativeWriteCapture.exe");

    public static void RevealInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Services.Log.Error("Reveal failed", ex); }
    }

    /// <summary>Start NativeWrite Capture (tray) with Windows via the documented per-user Run key.</summary>
    public static void SetCaptureAutostart(bool enabled)
    {
        try
        {
            using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (enabled) run.SetValue("NativeWriteCapture", $"\"{CaptureExePath}\" --tray");
            else run.DeleteValue("NativeWriteCapture", throwOnMissingValue: false);
        }
        catch (Exception ex) { Services.Log.Error("Autostart registration failed", ex); }
    }

    /// <summary>Plays the screenshot muncher once over the current screen (nothing is saved).</summary>
    public static void PreviewMuncher()
    {
        try { Process.Start(new ProcessStartInfo(CaptureExePath, "--munch-preview") { UseShellExecute = false }); }
        catch (Exception ex) { Services.Log.Error("Could not start NativeWrite Capture", ex); }
    }

    /// <summary>Shows or hides the floating capture button (starts the tray companion if needed).</summary>
    public static void SetFloatingCaptureButton(bool on)
    {
        try { Process.Start(new ProcessStartInfo(CaptureExePath, on ? "--floating-button on" : "--floating-button off") { UseShellExecute = false }); }
        catch (Exception ex) { Services.Log.Error("Could not reach NativeWrite Capture", ex); }
    }

    /// <summary>Asks the capture companion to capture (it captures before NativeWrite comes forward).</summary>
    public static bool LaunchCapture(string? mode, bool hideAppFirst)
    {
        try
        {
            var args = mode is null ? "--capture-now" : $"--capture-now --mode {mode}";
            // The companion waits until NativeWrite's windows have actually left the screen.
            if (hideAppFirst) args += " --after-app-hides";
            Process.Start(new ProcessStartInfo(CaptureExePath, args) { UseShellExecute = false });
            return true;
        }
        catch (Exception ex)
        {
            Services.Log.Error("Could not start NativeWrite Capture", ex);
            return false;
        }
    }
}
