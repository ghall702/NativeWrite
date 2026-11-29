using NativeWrite.App.Services;
using NativeWrite.Core.Document;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Settings;
using NativeWrite.Ipc;
using NativeWrite.Storage;

namespace NativeWrite.App.Shell;

/// <summary>
/// Process-wide services shared by every window: preferences, the note library, the single-instance
/// IPC server and the list of open windows (one document per window; extra documents opened from
/// Explorer get their own window).
/// </summary>
public static class AppServices
{
    private static NoteLibrary? _library;
    private static IpcServer? _ipc;

    public static AppPreferences Prefs { get; private set; } = new();
    public static List<MainWindow> Windows { get; } = new();

    public static void Initialize()
    {
        Prefs = PreferencesStore.Load();
        StrokeGeometryBuilder.PressureCurve = PressureCurve.FromPreset(Prefs.PressureCurve);
        if (Prefs.ReduceMotion is bool rm) Theme.ReduceMotion = rm;
        _ipc = new IpcServer(OnIpcMessage);
        _ipc.Start();
        IpcPaths.CleanInbox();
    }

    public static NoteLibrary Library => _library ??= OpenLibrary();

    private static NoteLibrary OpenLibrary()
    {
        var root = Prefs.LibraryPath ?? AppPaths.DefaultLibrary;
        try
        {
            var lib = new NoteLibrary(root, new LibraryIndex(AppPaths.LibraryIndexFile));
            lib.StartWatching();
            return lib;
        }
        catch (Exception ex)
        {
            Log.Error($"Library at {root} unavailable", ex);
            return new NoteLibrary(AppPaths.DefaultLibrary, new LibraryIndex(AppPaths.LibraryIndexFile));
        }
    }

    public static void ChangeLibrary(string newRoot)
    {
        _library?.Dispose();
        Prefs.LibraryPath = string.Equals(newRoot, AppPaths.DefaultLibrary, StringComparison.OrdinalIgnoreCase) ? null : newRoot;
        SavePreferences();
        _library = OpenLibrary();
    }

    public static void SavePreferences()
    {
        try { PreferencesStore.Save(Prefs); } catch (Exception ex) { Log.Error("Saving preferences failed", ex); }
    }

    /// <summary>Opens a document from Explorer / another instance: reuse an idle window, else a new one.</summary>
    public static async Task OpenFromOutsideAsync(string path, bool present = false)
    {
        // Already open? Bring that window forward.
        var existing = Windows.FirstOrDefault(w => string.Equals(w.CurrentDocumentPath, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) { existing.BringToFront(); return; }
        var kind = DocumentTypes.Detect(path);
        var idle = Windows.FirstOrDefault(w => !w.HasDocumentOpen) ?? (kind == DocumentKind.Notebook ? Windows.FirstOrDefault() : null);
        if (idle is null)
        {
            var w = new MainWindow(new LaunchRequest(path, null, null, present), secondary: true);
            w.Activate();
            return;
        }
        idle.BringToFront();
        await idle.OpenDocumentAsync(path, present);
    }

    /// <summary>Opens a document in its own window (several PDFs/presentations side by side).</summary>
    public static Task OpenInNewWindowAsync(string path)
    {
        var existing = Windows.FirstOrDefault(w => string.Equals(w.CurrentDocumentPath, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) { existing.BringToFront(); return Task.CompletedTask; }
        new MainWindow(new LaunchRequest(path, null, null), secondary: true).Activate();
        return Task.CompletedTask;
    }

    private static Task OnIpcMessage(IpcMessage msg)
    {
        var tcs = new TaskCompletionSource();
        var first = Windows.FirstOrDefault();
        if (first is null) { tcs.SetResult(); return tcs.Task; }
        first.DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                switch (msg.Type)
                {
                    case "capture" when msg.Path is not null:
                        await CaptureImporter.ImportAsync(Windows.FirstOrDefault(w => w.IsActiveWindow) ?? first, msg.Path,
                            msg.CapturedUtc == default ? DateTime.UtcNow : msg.CapturedUtc);
                        break;
                    case "open" when msg.Path is not null:
                        await OpenFromOutsideAsync(msg.Path, msg.Mode == "present");
                        break;
                    default:
                        first.BringToFront();
                        break;
                }
            }
            catch (Exception ex) { Log.Error("IPC handling failed", ex); }
            finally { tcs.TrySetResult(); }
        });
        return tcs.Task;
    }

    public static async Task ShutdownAsync()
    {
        if (_ipc is not null) await _ipc.DisposeAsync();
        _library?.Dispose();
    }
}
