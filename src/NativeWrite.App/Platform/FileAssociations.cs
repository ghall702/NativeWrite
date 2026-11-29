using Windows.System;

namespace NativeWrite.App.Platform;

/// <summary>
/// Default-app integration. NativeWrite registers itself (installer: ProgIDs, OpenWithProgids,
/// Capabilities and RegisteredApplications) so it appears in "Open with" and Default apps; the
/// choice itself stays with the user — Windows protects default associations, and NativeWrite only
/// opens the Settings page for them.
/// </summary>
internal static class FileAssociations
{
    public const string RegisteredAppName = "NativeWrite";

    public static async Task OpenDefaultAppsSettingsAsync()
    {
        // Windows 11 opens NativeWrite's own page in Default apps; older builds fall back to the list.
        if (!await Launcher.LaunchUriAsync(new Uri($"ms-settings:defaultapps?registeredAppUser={RegisteredAppName}")))
            await Launcher.LaunchUriAsync(new Uri("ms-settings:defaultapps"));
    }
}
