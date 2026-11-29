namespace NativeWrite.Present.Providers;

/// <summary>Engines that can edit or play presentations.</summary>
public enum ProviderKind
{
    /// <summary>Microsoft PowerPoint via its documented COM automation (slide show control).</summary>
    PowerPoint = 0,
    /// <summary>NativeWrite's integrated DeckCraft engine (bundled nwdeck).</summary>
    Integrated = 1,
    /// <summary>A separately installed DeckCraft app, driven through its JSON control channel.</summary>
    DeckCraftApp = 2,
    /// <summary>LibreOffice Impress (command-line slide show + window control).</summary>
    LibreOffice = 3,
    /// <summary>Apache OpenOffice Impress (command-line slide show + window control).</summary>
    OpenOffice = 4,
}

[Flags]
public enum ProviderCapabilities
{
    None = 0,
    Edit = 1,
    Play = 2,
    /// <summary>Playback renders inside NativeWrite (ink layer composited directly).</summary>
    InAppPlayback = 4,
    /// <summary>Playback in the provider's own window; NativeWrite overlays a synchronised ink window.</summary>
    OverlayPlayback = 8,
    /// <summary>Slide navigation can be driven programmatically.</summary>
    RemoteControl = 16,
    Video = 32,
    Morph = 64,
}

public sealed record ProviderInfo(ProviderKind Kind, string Name, bool Available, string? Path, string? Version,
    ProviderCapabilities Capabilities, string? Limitations = null);

public static class ProviderSelector
{
    /// <summary>Default slide-show preference (requirement: PowerPoint first when installed and working).</summary>
    public static readonly IReadOnlyList<ProviderKind> DefaultPlaybackOrder =
        new[] { ProviderKind.PowerPoint, ProviderKind.Integrated, ProviderKind.DeckCraftApp, ProviderKind.LibreOffice, ProviderKind.OpenOffice };

    /// <summary>Available playback engines in the order to try them (preferred first, then defaults).</summary>
    public static IReadOnlyList<ProviderInfo> PlaybackCandidates(IEnumerable<ProviderInfo> detected, ProviderKind? preferred = null)
    {
        var avail = detected.Where(p => p.Available && p.Capabilities.HasFlag(ProviderCapabilities.Play)).ToDictionary(p => p.Kind);
        var order = new List<ProviderKind>();
        if (preferred is { } pk) order.Add(pk);
        order.AddRange(DefaultPlaybackOrder.Where(k => k != preferred));
        return order.Where(avail.ContainsKey).Select(k => avail[k]).ToList();
    }

    /// <summary>Editing always uses the integrated engine (null when it is missing).</summary>
    public static ProviderInfo? Editor(IEnumerable<ProviderInfo> detected) =>
        detected.FirstOrDefault(p => p.Kind == ProviderKind.Integrated && p.Available);

    /// <summary>
    /// Tries each candidate until one starts. <paramref name="start"/> returns null on success or a
    /// reason on failure; the reasons are reported when every engine fails.
    /// </summary>
    public static async Task<(ProviderInfo? Started, IReadOnlyList<(ProviderInfo Provider, string Reason)> Failures)> StartWithFallbackAsync(
        IReadOnlyList<ProviderInfo> candidates, Func<ProviderInfo, Task<string?>> start)
    {
        var failures = new List<(ProviderInfo, string)>();
        foreach (var c in candidates)
        {
            string? reason;
            try { reason = await start(c).ConfigureAwait(true); }
            catch (Exception ex) { reason = ex.Message; }
            if (reason is null) return (c, failures);
            failures.Add((c, reason));
        }
        return (null, failures);
    }

    public static string DisplayName(ProviderKind k) => k switch
    {
        ProviderKind.PowerPoint => "Microsoft PowerPoint",
        ProviderKind.Integrated => "NativeWrite (built in)",
        ProviderKind.DeckCraftApp => "DeckCraft",
        ProviderKind.LibreOffice => "LibreOffice Impress",
        ProviderKind.OpenOffice => "Apache OpenOffice Impress",
        _ => k.ToString(),
    };

    /// <summary>Official download pages for the dependency guidance screen.</summary>
    public static string? DownloadUrl(ProviderKind k) => k switch
    {
        ProviderKind.PowerPoint => "https://www.microsoft.com/microsoft-365/powerpoint",
        ProviderKind.DeckCraftApp => "https://github.com/storytold/deckcraft/releases",
        ProviderKind.LibreOffice => "https://www.libreoffice.org/download/download-libreoffice/",
        ProviderKind.OpenOffice => "https://www.openoffice.org/download/",
        _ => null,
    };

    public static string? KnownLimitations(ProviderKind k) => k switch
    {
        ProviderKind.Integrated => "Embedded audio and video don't play and hyperlinks aren't clickable in the built-in show; some PowerPoint effects are approximated; .odp isn't supported (see the compatibility matrix).",
        ProviderKind.DeckCraftApp => "Plays in DeckCraft's window with a NativeWrite ink overlay.",
        ProviderKind.LibreOffice => "Plays in LibreOffice's window; navigation by keyboard messages; some PowerPoint animations differ.",
        ProviderKind.OpenOffice => "Plays in OpenOffice's window; older PowerPoint feature support.",
        _ => null,
    };
}
