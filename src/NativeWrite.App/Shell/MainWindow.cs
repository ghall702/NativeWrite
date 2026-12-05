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
using NativeWrite.Core.Document;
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
    private EditorSession? _session;
    private IDocumentView? _document;
    private readonly bool _secondary;
    private EditorView? _editor;
    private UIElement? _beforeSettings;
    private bool _closing;

    public MainWindow(LaunchRequest launch, bool secondary = false)
    {
        Title = "NativeWrite";
        ExtendsContentIntoTitleBar = true;
        _secondary = secondary;
        AppServices.Windows.Add(this);
        Activated += (_, e) => IsActiveWindow = e.WindowActivationState != WindowActivationState.Deactivated;

        _content = new Border();
        _root = new Grid { Background = new SolidColorBrush(Theme.Surface), RequestedTheme = ElementTheme.Light };
        _root.Children.Add(_content);
        _root.Loaded += (_, _) => _rootLoaded.TrySetResult();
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
        CrashGuard.EmergencySave = async () => { if (_session?.AutoSaver is { } a) await a.FlushAsync(); };
        Activated += FirstActivated;

        _ = StartAsync(launch);
    }

    private readonly TaskCompletionSource _rootLoaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim _dialogGate = new(1, 1);

    /// <summary>
    /// Shows a dialog once this window is on screen, one at a time. (Windows allows only one
    /// ContentDialog per window and none before the window has a XamlRoot; showing one too early —
    /// e.g. the "edit or copy?" question while a window opened from Explorer is still starting, or
    /// while the update offer is up — threw and left a blank window.)
    /// </summary>
    public async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        await _rootLoaded.Task;
        await _dialogGate.WaitAsync();
        try
        {
            dialog.XamlRoot = _root.XamlRoot;
            return await dialog.ShowAsync();
        }
        finally { _dialogGate.Release(); }
    }

    public AppPreferences Prefs => AppServices.Prefs;
    public NoteLibrary Library => AppServices.Library;
    public bool IsActiveWindow { get; private set; }
    public bool HasDocumentOpen => _session is not null || _document is not null;
    public string? CurrentDocumentPath => _document?.Path ?? _session?.Path;
    public new Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue => _root.DispatcherQueue;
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
        try { await StartCoreAsync(launch); }
        catch (Exception ex)
        {
            // Whatever went wrong, never leave an empty window: show the library and say why.
            Log.Error("Start-up failed", ex);
            try { await ShowLibraryAsync(); } catch (Exception ex2) { Log.Error("Showing the library failed", ex2); }
            await ShowMessageAsync("Something went wrong", $"NativeWrite couldn't open that.\n\n{ex.Message}");
        }
    }

    private async Task StartCoreAsync(LaunchRequest launch)
    {
        if (_secondary)
        {
            if (launch.CapturePath is not null) await CaptureImporter.ImportAsync(this, launch.CapturePath, DateTime.UtcNow);
            else if (launch.OpenPath is not null) await OpenDocumentAsync(launch.OpenPath, launch.Present);
            else await ShowLibraryAsync();
            return;
        }
        bool recovered = !Prefs.CleanShutdown;
        Prefs.CleanShutdown = false;
        SavePreferences();
        if (!Prefs.OnboardingComplete)
        {
            Navigate(new OnboardingView(this, async () => await ContinueLaunchAsync(launch, recovered: false)));
            return;
        }
        await ContinueLaunchAsync(launch, recovered);
        _ = Updater.CheckOnStartupAsync(this);
    }

    private async Task ContinueLaunchAsync(LaunchRequest launch, bool recovered)
    {
        if (launch.CapturePath is not null) { await CaptureImporter.ImportAsync(this, launch.CapturePath, DateTime.UtcNow); return; }
        if (launch.OpenPath is not null && File.Exists(launch.OpenPath)) { await OpenDocumentAsync(launch.OpenPath, launch.Present); return; }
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
        if (!await CloseSessionAsync()) return;
        Prefs.LastOpenNotePath = null;
        SavePreferences();
        SetFullScreen(false);
        Navigate(new LibraryView(this));
    }

    /// <summary>Opens any supported document in the mode its content calls for.</summary>
    public async Task OpenDocumentAsync(string path, bool present = false)
    {
        var kind = DocumentTypes.Detect(path);
        switch (kind)
        {
            case DocumentKind.Notebook: await OpenNoteAsync(path); break;
            case DocumentKind.Pdf: await OpenPdfAsync(path); break;
            case DocumentKind.Presentation:
                await OpenPresentationAsync(path);
                if (present && _document is Presenter.PresentationView deck) await deck.PresentAsync(0);
                break;
            default: await ShowMessageAsync("Can't open this file", $"{Path.GetFileName(path)} isn't a notebook, PDF or presentation NativeWrite can open."); break;
        }
    }

    /// <summary>
    /// Opens a PDF. Loading starts at once — while the "edit or copy?" question is on screen — so
    /// either answer opens instantly. "Work on a copy" opens the original immediately with all saves
    /// redirected to the copy; the copy file is written in the background.
    /// </summary>
    public async Task OpenPdfAsync(string path, string? password = null, PdfOpenMode? chosen = null)
    {
        var sw = Stopwatch.StartNew();
        var loading = Task.Run(() => NativeWrite.Pdf.PdfSession.Open(path, password));

        var mode = chosen ?? Prefs.PdfModeFor(path);
        if (mode == PdfOpenMode.Ask)
        {
            var (choice, remember) = await AskPdfModeAsync(path);
            if (choice == PdfOpenMode.Ask) { DisposeWhenLoaded(loading); return; } // cancelled
            mode = choice;
            if (remember) { Prefs.RememberPdfMode(path, mode); SavePreferences(); }
        }
        if (!await CloseSessionAsync()) { DisposeWhenLoaded(loading); return; }
        try
        {
            var session = await loading;
            if (mode == PdfOpenMode.WorkOnCopy) StartCopy(session, path);
            var view = new NativeWrite.App.Pdf.PdfView(this, session, sw.Elapsed.TotalMilliseconds);
            _document = view;
            Navigate(view);
            Prefs.TouchRecent(session.Path ?? path, DocumentKind.Pdf);
            SavePreferences();
        }
        catch (NativeWrite.Pdf.Documents.PdfPasswordRequiredException ex)
        {
            var pw = await AskPasswordAsync(Path.GetFileName(path), ex.WrongPassword);
            if (pw is not null) await OpenPdfAsync(path, pw, mode); else await ShowLibraryAsync();
        }
        catch (Exception ex)
        {
            Log.Error($"Could not open PDF {path}", ex);
            await ShowLibraryAsync();
            await ShowMessageAsync("Couldn't open this PDF", $"{Path.GetFileName(path)} could not be opened. It may be damaged or use an unsupported format.\n\n{ex.Message}");
        }
    }

    private static void DisposeWhenLoaded(Task<NativeWrite.Pdf.PdfSession> loading) =>
        _ = loading.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); }, TaskScheduler.Default);

    /// <summary>
    /// Work on a copy: redirect saves now (instant, so not even an immediate autosave can touch the
    /// master), then write the copy file in the background — next to the original, or in the
    /// library's "PDF copies" folder if that folder can't be written.
    /// </summary>
    private void StartCopy(NativeWrite.Pdf.PdfSession session, string original)
    {
        var copy = AppPreferences.PdfCopyPath(original, DateTime.Now, File.Exists);
        session.RedirectSavesTo(copy);
        Prefs.RememberPdfMode(copy, PdfOpenMode.EditOriginal); // reopening the copy just edits it
        var dq = _root.DispatcherQueue;
        _ = Task.Run(() =>
        {
            try { session.WriteCopy(); Log.Info($"Working on a copy: {copy}"); }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException)
            {
                var folder = Path.Combine(Library.Root, "PDF copies");
                Directory.CreateDirectory(folder);
                var fallback = AppPreferences.PdfCopyPath(original, DateTime.Now, File.Exists, folder);
                dq.TryEnqueue(() =>
                {
                    session.RedirectSavesTo(fallback);
                    Prefs.RememberPdfMode(fallback, PdfOpenMode.EditOriginal);
                    _ = Task.Run(() =>
                    {
                        try { session.WriteCopy(); Log.Info($"Working on a copy: {fallback}"); }
                        catch (Exception e2) { Log.Error("Creating the PDF copy failed", e2); }
                    });
                });
            }
            catch (Exception e) { Log.Error("Creating the PDF copy failed", e); }
        });
    }

    /// <summary>"Edit this PDF" / "Work on a copy" (Ask = cancelled), and whether to remember it for this file.</summary>
    private async Task<(PdfOpenMode Mode, bool Remember)> AskPdfModeAsync(string path)
    {
        bool readOnly;
        try { readOnly = new FileInfo(path).IsReadOnly; } catch { readOnly = false; }
        var text = Theme.Text(readOnly
            ? "This PDF is read-only, so changes can't be saved into it. Work on a copy to keep your handwriting."
            : "Edit this PDF: your handwriting is saved into this file (and syncs, e.g. through OneDrive).\nWork on a copy: the original stays untouched — perfect for a master worksheet.", 14);
        text.TextWrapping = TextWrapping.Wrap;
        var remember = new CheckBox { Content = "Remember for this PDF" };
        var d = new ContentDialog
        {
            Title = $"Open “{Path.GetFileName(path)}”",
            Content = new StackPanel { Spacing = 14, Children = { text, remember } },
            PrimaryButtonText = "Edit this PDF", SecondaryButtonText = "Work on a copy", CloseButtonText = "Cancel",
            DefaultButton = readOnly ? ContentDialogButton.Secondary : ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = !readOnly,
        };
        var r = await ShowDialogAsync(d);
        var mode = r switch { ContentDialogResult.Primary => PdfOpenMode.EditOriginal, ContentDialogResult.Secondary => PdfOpenMode.WorkOnCopy, _ => PdfOpenMode.Ask };
        return (mode, remember.IsChecked == true && mode != PdfOpenMode.Ask);
    }

    private async Task<string?> AskPasswordAsync(string name, bool wrong)
    {
        var box = new PasswordBox { Header = wrong ? "That password is incorrect. Try again:" : "Password" };
        var d = new ContentDialog { Title = $"“{name}” is protected", Content = box, PrimaryButtonText = "Open", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        return await ShowDialogAsync(d) == ContentDialogResult.Primary ? box.Password : null;
    }

    public async Task OpenPresentationAsync(string? path)
    {
        if (!await CloseSessionAsync()) return;
        try
        {
            var view = await NativeWrite.App.Presenter.PresentationView.OpenAsync(this, path);
            if (view is null) { await ShowLibraryAsync(); return; }
            _document = view;
            Navigate(view);
            if (path is not null) { Prefs.TouchRecent(path, DocumentKind.Presentation); SavePreferences(); }
        }
        catch (Exception ex)
        {
            Log.Error($"Could not open presentation {path}", ex);
            await ShowLibraryAsync();
            await ShowMessageAsync("Couldn't open this presentation", $"{Path.GetFileName(path)} could not be opened.\n\n{ex.Message}");
        }
    }

    internal IDocumentView? CurrentDocument => _document;

    public async Task OpenNoteAsync(string path)
    {
        if (!await CloseSessionAsync()) return;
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
            Prefs.TouchRecent(path, DocumentKind.Notebook);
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
        if (!await CloseSessionAsync()) return;
        var title = $"Note {DateTime.Now:d MMM yyyy HH.mm}";
        var file = await Task.Run(() => Library.CreateNote(folder, title, Prefs.DefaultPageSettings, out _));
        var path = file.Path;
        file.Dispose();
        await OpenNoteAsync(path);
    }

    internal EditorView? CurrentEditor => _editor;

    /// <summary>Closes the open document (asking to save PDFs/presentations). False = the user cancelled.</summary>
    /// <summary>Before installing an update: close the open document (saving / asking as usual).</summary>
    internal async Task<bool> CloseDocumentForUpdateAsync()
    {
        var note = _session?.Path;
        if (!await CloseSessionAsync()) return false;
        if (!_secondary) Prefs.LastOpenNotePath = note; // reopen it after the update
        return true;
    }

    private async Task<bool> CloseSessionAsync()
    {
        if (_document is { } doc)
        {
            if (!await doc.ConfirmCloseAsync()) return false;
            _document = null;
            await doc.DisposeAsync();
            SetFullScreen(false);
        }
        if (_session is null) return true;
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
                session.File?.SetThumbnail(png);
            }
        }
        catch (Exception ex) { Log.Error("Thumbnail failed", ex); }
        await session.DisposeAsync();
        return true;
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
    public void ChangeLibrary(string newRoot) => AppServices.ChangeLibrary(newRoot);

    public void SavePreferences() => AppServices.SavePreferences();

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
        var d = new ContentDialog { Title = title, Content = message, CloseButtonText = "OK" };
        try { await ShowDialogAsync(d); } catch (Exception ex) { Log.Error("Message dialog failed", ex); }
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
            if (!await CloseSessionAsync()) { _closing = false; return; }
            AppServices.Windows.Remove(this);
            if (!_secondary || AppServices.Windows.Count == 0)
            {
                if (!_secondary) Prefs.LastOpenNotePath = lastNote; // restore this note next launch
                if (AppServices.Windows.Count == 0)
                {
                    Prefs.CleanShutdown = true;
                    SavePreferences();
                    await AppServices.ShutdownAsync();
                }
            }
        }
        catch (Exception ex) { Log.Error("Shutdown error", ex); }
        Close();
    }
}
