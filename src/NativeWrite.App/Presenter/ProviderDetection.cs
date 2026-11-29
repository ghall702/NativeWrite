using Microsoft.Win32;
using NativeWrite.Present.Engine;
using NativeWrite.Present.Providers;

namespace NativeWrite.App.Presenter;

/// <summary>
/// Finds installed presentation engines (documented registration only: COM ProgIDs, App Paths and
/// the UNO install keys LibreOffice/OpenOffice write). Runs only when a presentation is opened.
/// </summary>
internal static class ProviderDetection
{
    private static IReadOnlyList<ProviderInfo>? _cache;

    public static IReadOnlyList<ProviderInfo> DetectAll(bool refresh = false)
    {
        if (_cache is not null && !refresh) return _cache;
        var list = new List<ProviderInfo>
        {
            new(ProviderKind.Integrated, ProviderSelector.DisplayName(ProviderKind.Integrated), DeckEngine.Available, null, "DeckCraft d3fce58",
                ProviderCapabilities.Edit | ProviderCapabilities.Play | ProviderCapabilities.InAppPlayback | ProviderCapabilities.Morph, ProviderSelector.KnownLimitations(ProviderKind.Integrated)),
        };
        var pp = PowerPointPath();
        list.Add(new(ProviderKind.PowerPoint, ProviderSelector.DisplayName(ProviderKind.PowerPoint), pp is not null, pp, null,
            ProviderCapabilities.Play | ProviderCapabilities.OverlayPlayback | ProviderCapabilities.RemoteControl | ProviderCapabilities.Video | ProviderCapabilities.Morph));
        var dc = AppPath("deckcraft.exe") ?? FirstExisting(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "DeckCraft", "DeckCraft.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DeckCraft", "DeckCraft.exe"));
        list.Add(new(ProviderKind.DeckCraftApp, ProviderSelector.DisplayName(ProviderKind.DeckCraftApp), dc is not null, dc, null,
            ProviderCapabilities.Play | ProviderCapabilities.OverlayPlayback | ProviderCapabilities.RemoteControl | ProviderCapabilities.Video, ProviderSelector.KnownLimitations(ProviderKind.DeckCraftApp)));
        var lo = UnoSoffice("LibreOffice") ?? FirstExisting(@"C:\Program Files\LibreOffice\program\soffice.exe");
        list.Add(new(ProviderKind.LibreOffice, ProviderSelector.DisplayName(ProviderKind.LibreOffice), lo is not null, lo, null,
            ProviderCapabilities.Play | ProviderCapabilities.OverlayPlayback | ProviderCapabilities.Video, ProviderSelector.KnownLimitations(ProviderKind.LibreOffice)));
        var oo = UnoSoffice("OpenOffice") ?? FirstExisting(@"C:\Program Files (x86)\OpenOffice 4\program\soffice.exe", @"C:\Program Files\OpenOffice 4\program\soffice.exe");
        list.Add(new(ProviderKind.OpenOffice, ProviderSelector.DisplayName(ProviderKind.OpenOffice), oo is not null, oo, null,
            ProviderCapabilities.Play | ProviderCapabilities.OverlayPlayback, ProviderSelector.KnownLimitations(ProviderKind.OpenOffice)));
        return _cache = list;
    }

    private static string? PowerPointPath()
    {
        try
        {
            using var clsid = Registry.ClassesRoot.OpenSubKey(@"PowerPoint.Application\CLSID");
            if (clsid?.GetValue(null) is not string) return null;
            return AppPath("powerpnt.exe") ?? "PowerPoint.Application";
        }
        catch { return null; }
    }

    private static string? AppPath(string exe)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var k = hive.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exe}");
                if (k?.GetValue(null) is string p && File.Exists(p.Trim('"'))) return p.Trim('"');
            }
            catch { }
        }
        return null;
    }

    private static string? UnoSoffice(string vendor)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var k = root.OpenSubKey($@"SOFTWARE\{vendor}\UNO\InstallPath");
                if (k?.GetValue(null) is string dir)
                {
                    var exe = Path.Combine(dir, "soffice.exe");
                    if (File.Exists(exe)) return exe;
                }
            }
            catch { }
        }
        return null;
    }

    private static string? FirstExisting(params string[] paths) => paths.FirstOrDefault(File.Exists);
}
