using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NativeWrite.App.Shell;
using NativeWrite.Core.Updates;

namespace NativeWrite.App.Services;

/// <summary>
/// Checks GitHub for a newer NativeWrite when the app opens and asks before updating.
/// Update = close documents (normal save prompts), download this machine's setup .exe, verify its
/// SHA-256 against the digest GitHub publishes for the asset, run the installer silently (it
/// closes and relaunches NativeWrite) and exit. Only api.github.com / github.com are contacted;
/// nothing about the user or their notes is sent.
/// </summary>
internal static class Updater
{
    private static readonly HttpClient Http = CreateClient();
    private static bool _checkedThisRun;

    public static Version CurrentVersion => typeof(Updater).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 1, 0);

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NativeWrite-Updater", "1"));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    /// <summary>Called once after the first window is up. Quiet unless an update is available.</summary>
    public static async Task CheckOnStartupAsync(MainWindow window)
    {
        if (_checkedThisRun || !window.Prefs.CheckForUpdates) return;
        _checkedThisRun = true;
        await Task.Delay(TimeSpan.FromSeconds(4)); // let the first note/PDF open first
        await CheckAsync(window, userAsked: false);
    }

    /// <summary>Settings › "Check for updates".</summary>
    public static Task CheckNowAsync(MainWindow window) => CheckAsync(window, userAsked: true);

    private static async Task CheckAsync(MainWindow window, bool userAsked)
    {
        ReleaseInfo? release;
        try
        {
            var json = await Http.GetStringAsync(ReleaseInfo.LatestReleaseApi);
            release = ReleaseInfo.Parse(json);
            window.Prefs.LastUpdateCheckUtc = DateTime.UtcNow;
            window.SavePreferences();
        }
        catch (Exception ex)
        {
            Log.Info($"Update check failed: {ex.Message}");
            if (userAsked) await window.ShowMessageAsync("Couldn't check for updates", "NativeWrite couldn't reach GitHub. Check your internet connection and try again.");
            return;
        }
        if (release is null || !release.IsNewerThan(CurrentVersion))
        {
            Log.Info($"Up to date ({CurrentVersion}; latest {release?.Tag ?? "unknown"})");
            if (userAsked) await window.ShowMessageAsync("You're up to date", $"NativeWrite {CurrentVersion} is the latest version.");
            return;
        }
        if (!userAsked && window.Prefs.SkippedUpdate == release.Tag) return;
        await OfferAsync(window, release);
    }

    private static async Task OfferAsync(MainWindow window, ReleaseInfo release)
    {
        var text = new TextBlock
        {
            Text = $"NativeWrite {release.Version} is available — you have {CurrentVersion}.\n\nUpdating takes about a minute: your notes and PDFs are saved first, then NativeWrite restarts.",
            TextWrapping = TextWrapping.Wrap,
        };
        var d = new ContentDialog
        {
            Title = "Update available", Content = text, PrimaryButtonText = "Update now", SecondaryButtonText = "Skip this version",
            CloseButtonText = "Later", DefaultButton = ContentDialogButton.Primary, XamlRoot = window.XamlRoot,
        };
        ContentDialogResult r;
        try { r = await d.ShowAsync(); } catch { return; } // another dialog is open; ask next time
        if (r == ContentDialogResult.Secondary) { window.Prefs.SkippedUpdate = release.Tag; window.SavePreferences(); return; }
        if (r != ContentDialogResult.Primary) return;
        await UpdateAsync(window, release);
    }

    private static bool IsInstalled => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    private static async Task UpdateAsync(MainWindow window, ReleaseInfo release)
    {
        var asset = release.InstallerFor(RuntimeInformation.ProcessArchitecture);
        if (!IsInstalled || asset is null)
        {
            // Portable copy (or no verifiable installer): send the user to the release page.
            await Windows.System.Launcher.LaunchUriAsync(new Uri(release.PageUrl));
            return;
        }

        // Close every open document the normal way (notes autosave; PDFs/decks may ask).
        foreach (var w in AppServices.Windows.ToList())
            if (!await w.CloseDocumentForUpdateAsync()) return;

        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Width = 320 };
        var status = new TextBlock { Text = $"Downloading NativeWrite {release.Version}…" };
        using var cts = new CancellationTokenSource();
        var progress = new ContentDialog
        {
            Title = "Updating NativeWrite", Content = new StackPanel { Spacing = 12, Children = { status, bar } },
            CloseButtonText = "Cancel", XamlRoot = window.XamlRoot,
        };
        progress.CloseButtonClick += (_, _) => cts.Cancel();
        _ = progress.ShowAsync();

        string file;
        try
        {
            var dir = Path.Combine(NativeWrite.Ipc.IpcPaths.AppData, "Updates");
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.GetFiles(dir, "*.exe")) try { File.Delete(old); } catch { }
            file = Path.Combine(dir, asset.Name);
            var dq = window.DispatcherQueue;
            await Task.Run(async () =>
            {
                using var resp = await Http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? asset.Size;
                await using var src = await resp.Content.ReadAsStreamAsync(cts.Token);
                await using var dst = File.Create(file);
                var buf = new byte[1 << 16];
                long done = 0; int n; long lastReport = 0;
                while ((n = await src.ReadAsync(buf, cts.Token)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), cts.Token);
                    done += n;
                    if (total > 0 && done - lastReport > total / 100) { lastReport = done; double v = done / (double)total; dq.TryEnqueue(() => bar.Value = v); }
                }
            }, cts.Token);
            status.Text = "Checking the download…";
            if (!await Task.Run(() => ReleaseInfo.Verify(asset, file)))
            {
                try { File.Delete(file); } catch { }
                throw new InvalidOperationException("The downloaded installer didn't match the published checksum, so it wasn't run.");
            }
        }
        catch (OperationCanceledException) { progress.Hide(); return; }
        catch (Exception ex)
        {
            progress.Hide();
            Log.Error("Update download failed", ex);
            await window.ShowMessageAsync("Couldn't update", ex.Message);
            return;
        }

        status.Text = "Installing… NativeWrite will restart.";
        // Same install scope as now: per-user unless NativeWrite lives in Program Files (then Windows asks for permission).
        bool allUsers = AppContext.BaseDirectory.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase);
        var args = $"/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH=1 {(allUsers ? "/ALLUSERS" : "/CURRENTUSER")}";
        try
        {
            Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
            Log.Info($"Started update to {release.Tag}");
        }
        catch (Exception ex)
        {
            progress.Hide();
            Log.Error("Starting the installer failed", ex);
            await window.ShowMessageAsync("Couldn't update", ex.Message);
            return;
        }
        window.Prefs.CleanShutdown = true;
        window.SavePreferences();
        await AppServices.ShutdownAsync();
        Application.Current.Exit();
    }
}
