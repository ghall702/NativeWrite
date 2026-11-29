using System.Runtime.InteropServices;
using Microsoft.Win32;
using NativeWrite.Core.Profiles;

namespace NativeWrite.App.Platform;

/// <summary>Collects pen/touch/display facts to recommend a device profile on first launch.</summary>
internal static class HardwareDetector
{
    public static HardwareInfo Detect()
    {
        bool integratedPen = false, externalPen = false, touch = false;
        int maxContacts = 0;
        double diagonal = 0;
        try
        {
            int digitizer = Win32.GetSystemMetrics(Win32.SM_DIGITIZER);
            integratedPen = (digitizer & Win32.NID_INTEGRATED_PEN) != 0;
            externalPen = (digitizer & Win32.NID_EXTERNAL_PEN) != 0;
            touch = (digitizer & (Win32.NID_INTEGRATED_TOUCH | Win32.NID_EXTERNAL_TOUCH)) != 0;
            maxContacts = Win32.GetSystemMetrics(Win32.SM_MAXIMUMTOUCHES);

            uint count = 0;
            if (Win32.GetPointerDevices(ref count, null) && count > 0)
            {
                var devices = new Win32.POINTER_DEVICE_INFO[count];
                if (Win32.GetPointerDevices(ref count, devices))
                {
                    foreach (var d in devices)
                    {
                        if (d.pointerDeviceType == Win32.POINTER_DEVICE_TYPE.INTEGRATED_PEN) integratedPen = true;
                        if (d.pointerDeviceType == Win32.POINTER_DEVICE_TYPE.EXTERNAL_PEN) externalPen = true;
                        if (d.pointerDeviceType == Win32.POINTER_DEVICE_TYPE.TOUCH)
                        {
                            touch = true;
                            maxContacts = Math.Max(maxContacts, d.maxActiveContacts);
                            diagonal = Math.Max(diagonal, MonitorDiagonalInches(d.monitor));
                        }
                    }
                }
            }
        }
        catch (Exception ex) { Services.Log.Error("Hardware detection failed", ex); }

        string? manufacturer = null, model = null;
        try
        {
            using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            manufacturer = bios?.GetValue("SystemManufacturer") as string;
            model = bios?.GetValue("SystemProductName") as string;
        }
        catch { }

        return new HardwareInfo
        {
            HasIntegratedPen = integratedPen, HasExternalPen = externalPen, HasTouch = touch, MaxTouchContacts = maxContacts,
            TouchDisplayDiagonalInches = diagonal, IsArm64 = RuntimeInformation.OSArchitecture == Architecture.Arm64,
            Manufacturer = manufacturer, Model = model,
        };
    }

    private static double MonitorDiagonalInches(nint monitor)
    {
        if (monitor == 0) return 0;
        var mi = new Win32.MONITORINFO { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };
        if (!Win32.GetMonitorInfoW(monitor, ref mi)) return 0;
        if (Win32.GetDpiForMonitor(monitor, Win32.MDT_RAW_DPI, out uint dx, out uint dy) != 0 || dx == 0 || dy == 0) return 0;
        double w = (mi.rcMonitor.Right - mi.rcMonitor.Left) / (double)dx;
        double h = (mi.rcMonitor.Bottom - mi.rcMonitor.Top) / (double)dy;
        return Math.Sqrt(w * w + h * h);
    }
}
