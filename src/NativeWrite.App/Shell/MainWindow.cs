using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using NativeWrite.App.Editor;
using NativeWrite.App.Library;
using NativeWrite.App.Onboarding;
using NativeWrite.App.Platform;
using NativeWrite.App.Rendering;
using NativeWrite.App.Services;
using NativeWrite.App.SettingsUi;
using NativeWrite.Core.Diagnostics;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Settings;
using NativeWrite.Ipc;
using NativeWrite.Storage;
using Windows.Graphics;

namespace NativeWrite.App.Shell;

public sealed class MainWindow : Window, IShell
{
    private readonly Grid _root;
    private readonly Border _content;
    private NoteLibrary _library;
    private IpcServer? _ipc;
    private EditorSession? _session;
    private EditorView? _editor;
    private UIElement? _beforeSettings;
    private bool _closing;

    public MainWindow(LaunchRequest launch)
    {
        Title = "NativeWrite";
        ExtendsContentIntoTitleBar = true;
        Prefs = PreferencesStore.Load();
        StrokeGeometryBuilder.PressureCurve = PressureCurve.FromPreset(Prefs.PressureCurve);
        if (Prefs.ReduceMotion is bool rm) Theme.ReduceMotion = rm;
        _library = OpenLibrary();

        _content = new Border();
        _root = new Grid { Background = new SolidColorBrush(Theme.Surface), RequestedTheme = ElementTheme.Light };
        _root.Children.Add(_content);
        Content = _root;

        try { AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "NativeWrite.ico")); } catch { }
        var tb = AppWindow.TitleBar;
        tb.ButtonBackgroundColor = Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Colors.Transparent;
        tb.ButtonForegroundColor = Theme.TextPrimary;
        tb.ButtonHoverBackgroundColor = Theme.Selected;
        tb.PreferredHeightOption = TitleBarHeightOption.Tall;
        SizeWindow();

        AppWindow.Closing += OnClosing;
        _ipc = new IpcServer(OnIpcMessage);
        _ipc.Start();
        IpcPaths.CleanInbox();
        CrashGuard.EmergencySave = async () => { if (_session is not null) await _session.AutoSaver.FlushAsync(); };
        Activated += FirstActivated;

        _ = StartAsync(launch);
    }

    public AppPreferences Prefs { get; }
    public NoteLibrary Library => _library;
    public nint Hwnd => WinRT.Interop.WindowNative.GetWindowHandle(this);
    public XamlRoot XamlRoot => _root.XamlRoot;
    public bool IsFullScreen => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;

    public double CaptionButtonsWidth
    {
        get
        {
            double scale = _root.XamlRoot?.RasterizationScale ?? 1;
            double inset = AppWindow.TitleBar.RightInset / scale;
            return inset > 0 ? inset : 140;
        }
    }

    private NoteLibrary OpenLibrary()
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
            // Library folder unavailable (e.g. removed USB drive): fall back to the default.
            Log.Error($"Library at {root} unavailable", ex);
            return new NoteLibrary(AppPaths.DefaultLibrary, new LibraryIndex(AppPaths.LibraryIndexFile));
        }
    }

    private void FirstActivated(object sender, WindowActivatedEventArgs e)
    {
        Activated -= FirstActivated;
        PerfStats.StartupToInteractiveMs = Program.StartupClock.Elapsed.TotalMilliseconds;
        Log.Info($"Window activated after {PerfStats.StartupToInteractiveMs:0} ms");
    }

    private void SizeWindow()
    {
        try
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int w = (int)(area.Width * 0.82), h = (int)(area.Height * 0.88);
            AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
            if (Prefs.Profile == NativeWrite.Core.Profiles.DeviceProfileKind.Smartboard && AppWindow.Presenter is OverlappedPresenter op) op.Maximize();
        }
        catch { }
    }

    // ---- Navigation --------------------------------------------------------------------------

    private void Navigate(UIElement view)
    {
        if (!Theme.ReduceMotion)
            _content.ChildTransitions = new TransitionCollection { new EntranceThemeTransition { FromVerticalOffset = 12 } };
        _content.Child = view;
    }

    private async Task StartAsync(LaunchRequest launch)
    {
        bool recovered = !Prefs.CleanShutdown;
        Prefs.CleanShutdown = false;
        SavePreferences();
        if (!Prefs.OnboardingComplete)
        {
            Navigate(new OnboardingView(this, async () => await ContinueLaunchAsync(launch, recovered: false)));
            return;
        }
        await ContinueLaunchAsync(launch, recovered);
    }

    private async Task ContinueLaunchAsync(LaunchRequest launch, bool recovered)
    {
        if (launch.CapturePath is not null) { await CaptureImporter.ImportAsync(this, launch.CapturePath, DateTime.UtcNow); return; }
        if (launch.OpenPath is not null && File.Exists(launch.OpenPath)) { await OpenNoteAsync(launch.OpenPath); return; }
        if (Prefs.LastOpenNotePath is { } last && File.Exists(last))
        {
            await OpenNoteAsync(last);
            if (recovered) _editor?.ShowToast("NativeWrite closed unexpectedly — your note was recovered.");
            return;
        }
        await ShowLibraryAsync();
    }

    public async Task ShowLibraryAsync()
    {
        await CloseSessionAsync();
        Prefs.LastOpenNotePath = null;
        SavePreferences();
        SetFullScreen(false);
        Navigate(new LibraryView(this));
    }

    public async Task OpenNoteAsync(string path)
    {
        await CloseSessionAsync();
        try
        {
            var sw = Stopwatch.StartNew();
            var (file, doc) = await Task.Run(() =>
            {
                var f = NoteFile.Open(path);
                return (f, f.Load());
            });
            Log.Info($"Opened {Path.GetFileName(path)} ({doc.Pages.Count} pages) in {sw.ElapsedMilliseconds} ms");
            _session = new EditorSession(doc, file, a => _root.DispatcherQueue.TryEnqueue(() => a()));
            _editor = new EditorView(this, _session);
            Navigate(_editor);
            Prefs.LastOpenNotePath = path;
            SavePreferences();
        }
        catch (Exception ex)
        {
            Log.Error($"Could not open {path}", ex);
            await ShowLibraryAsync();
            await ShowMessageAsync("Couldn't open note", ex is NoteFormatException ? ex.Message : $"{Path.GetFileName(path)} could not be opened.\n{ex.Message}");
        }
    }

    public async Task CreateNoteAsync(string? folder)
    {
        await CloseSessionAsync();
        var title = $"Note {DateTime.Now:d MMM yyyy HH.mm}";
        var file = await Task.Run(() => _library.CreateNote(folder, title, Prefs.DefaultPageSettings, out _));
        var path = file.Path;
        file.Dispose();
        await OpenNoteAsync(path);
    }

    internal EditorView? CurrentEditor => _editor;

    private async Task CloseSessionAsync()
    {
        if (_session is null) return;
        var session = _session;
        var editor = _editor;
        _session = null;
        _editor = null;
        editor?.OnClosing();
        try
        {
            // Library thumbnail of the first page.
            if (editor?.Canvas.Device is { } device && session.Document.Pages.Count > 0)
            {
                var png = await PagePainter.RenderPngAsync(device, session.Document.Pages[0], session.Document.Settings, editor.Canvas.Images, 300);
                session.File.SetThumbnail(png);
            }
        }
        catch (Exception ex) { Log.Error("Thumbnail failed", ex); }
        await session.DisposeAsync();
    }

    public void ShowSettings()
    {
        _beforeSettings = _content.Child;
        Navigate(new SettingsView(this, CloseSettings));
    }

    private void CloseSettings()
    {
        if (_beforeSettings is not null) Navigate(_beforeSettings);
        _beforeSettings = null;
        _editor?.Controller.UpdateInputSettings();
    }

    /// <summary>Switches to a different library folder (after a move or "use existing").</summary>
    public void ChangeLibrary(string newRoot)
    {
        _library.Dispose();
        Prefs.LibraryPath = string.Equals(newRoot, AppPaths.DefaultLibrary, StringComparison.OrdinalIgnoreCase) ? null : newRoot;
        SavePreferences();
        _library = OpenLibrary();
    }

    public void SavePreferences()
    {
        try { PreferencesStore.Save(Prefs); } catch (Exception ex) { Log.Error("Saving preferences failed", ex); }
    }

    public void SetTitleBarDragRegion(UIElement element)
    {
        try { SetTitleBar(element); } catch { }
    }

    public void SetFullScreen(bool on)
    {
        if (on == IsFullScreen) return;
        AppWindow.SetPresenter(on ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
    }

    public void LaunchCapture(CaptureMode? mode)
    {
        // Minimise first so the capture shows what is behind NativeWrite.
        if (AppWindow.Presenter is OverlappedPresenter op) op.Minimize();
        if (!ShellIntegration.LaunchCapture(mode?.ToString(), hideAppFirst: true))
        {
            BringToFront();
            _editor?.ShowToast("NativeWrite Capture is not installed next to the app.");
        }
    }

    public void BringToFront()
    {
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter op && op.State == OverlappedPresenterState.Minimized) op.Restore();
            AppWindow.Show();
            Win32.SetForegroundWindow(Hwnd);
            Activate();
        }
        catch { }
    }

    public async Task ShowMessageAsync(string title, string message)
    {
        if (_root.XamlRoot is null) return;
        var d = new ContentDialog { Title = title, Content = message, CloseButtonText = "OK", XamlRoot = _root.XamlRoot };
        try { await d.ShowAsync(); } catch { }
    }

    // ---- IPC -------------------------------------------------------------------------------

    private Task OnIpcMessage(IpcMessage msg)
    {
        var tcs = new TaskCompletionSource();
        _root.DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                switch (msg.Type)
                {
                    case "capture" when msg.Path is not null:
                        await CaptureImporter.ImportAsync(this, msg.Path, msg.CapturedUtc == default ? DateTime.UtcNow : msg.CapturedUtc);
                        break;
                    case "open" when msg.Path is not null:
                        BringToFront();
                        await OpenNoteAsync(msg.Path);
                        break;
                    default:
                        BringToFront();
                        break;
                }
            }
            catch (Exception ex) { Log.Error("IPC handling failed", ex); }
            finally { tcs.TrySetResult(); }
        });
        return tcs.Task;
    }

    // ---- Shutdown --------------------------------------------------------------------------

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closing) return;
        args.Cancel = true;
        _closing = true;
        try
        {
            var lastNote = _session?.Path;
            await CloseSessionAsync();
            Prefs.LastOpenNotePath = lastNote; // restore this note next launch
            Prefs.CleanShutdown = true;
            SavePreferences();
            if (_ipc is not null) await _ipc.DisposeAsync();
            _library.Dispose();
        }
        catch (Exception ex) { Log.Error("Shutdown error", ex); }
        Close();
    }
}
