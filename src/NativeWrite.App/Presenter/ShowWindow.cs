using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NativeWrite.App.Controls;
using NativeWrite.App.Editor;
using NativeWrite.App.Rendering;
using NativeWrite.App.Services;
using NativeWrite.App.Shell;
using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Profiles;
using NativeWrite.Present.Annotations;
using NativeWrite.Present.Engine;
using Windows.Graphics;
using Windows.Graphics.DirectX;
using Windows.System;

using Page = NativeWrite.Core.Document.Page;
using RectF = NativeWrite.Core.Geometry.RectF;

namespace NativeWrite.App.Presenter;

/// <summary>Live slide-show frames as the background of the current slide's annotation page.</summary>
internal sealed class LiveShowBackgrounds : IPageBackgroundProvider
{
    private CanvasBitmap? _frame;
    public Page? Current { get; set; }
    public bool Blank { get; set; }
    public Windows.UI.Color BlankColor { get; set; } = Colors.Black;
    public event Action<Page?>? Updated;

    public void SetFrame(CanvasBitmap frame)
    {
        var old = _frame;
        _frame = frame;
        old?.Dispose();
        Updated?.Invoke(Current);
    }

    public void Refresh() => Updated?.Invoke(null);

    public bool IsLive(Page page) => page == Current;

    public void Draw(CanvasDrawingSession ds, CanvasDevice device, Page page, float pixelsPerMm, RectF? visibleMm)
    {
        var r = new Windows.Foundation.Rect(0, 0, page.Size.Width, page.Size.Height);
        if (Blank) { ds.FillRectangle(r, BlankColor); return; }
        if (page == Current && _frame is not null && _frame.Device == device) ds.DrawImage(_frame, r, _frame.Bounds, 1f, CanvasImageInterpolation.Linear);
        else ds.FillRectangle(r, Colors.Black);
    }
}

/// <summary>
/// The integrated slide show (Present + Annotate modes). DeckCraft plays steps, animations and
/// transitions; NativeWrite composites each frame as the background of the slide's ink page, so
/// handwriting floats above a live, animated slide — never a flattened image. Ink lives in
/// slide-relative millimetres per slide and survives navigation, resizing and display changes.
/// </summary>
public sealed class ShowWindow : Window
{
    private readonly IShell _shell;
    private readonly PresentationView _owner;
    private readonly DeckEngine _engine;
    private readonly SlideAnnotations _annotations;
    private readonly int _from;
    private readonly bool _windowed;
    private readonly Grid _root = new() { Background = new SolidColorBrush(Colors.Black) };
    private InkCanvasHost _canvas = null!;
    private readonly LiveShowBackgrounds _backgrounds = new();
    private readonly Border _interactCatcher = new() { Background = new SolidColorBrush(Colors.Transparent), Visibility = Visibility.Collapsed };
    private Grid _toolbar = null!;
    private Border _toolbarHost = null!;
    private Border _collapsed = null!;
    private TextBlock _counter = null!;
    private ToolButton _modeButton = null!;
    private EditorToolbar? _inkTools;
    private InkTools? _tools;
    private PresenterWindow? _presenter;
    private ShowInfo _info = new();
    private bool _annotate = true;
    private bool _rendering, _renderAgain, _loopActive, _ended;
    private DisplayArea? _display;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _displayWatch;

    public ShowWindow(IShell shell, PresentationView owner, SlideAnnotations annotations, int fromSlide, bool windowed)
    {
        _shell = shell;
        _owner = owner;
        _engine = owner.Engine;
        _annotations = annotations;
        _from = fromSlide;
        _windowed = windowed;
        Title = "Slide show — NativeWrite";
        ExtendsContentIntoTitleBar = true;
        Content = _root;
        _displayWatch = _root.DispatcherQueue.CreateTimer();
        _displayWatch.Interval = TimeSpan.FromSeconds(2);
        _displayWatch.Tick += (_, _) => CheckDisplays();
        Closed += (_, _) => Cleanup();
        _annotations.LayerReplaced += RebuildCanvas;
    }

    internal SlideAnnotations Annotations => _annotations;
    internal LiveShowBackgrounds Backgrounds => _backgrounds;
    internal ShowInfo Info => _info;
    internal DeckEngine Engine => _engine;

    public bool Start()
    {
        if (!_engine.StartShow(_from)) return false;
        _info = _engine.ShowInfo;
        BuildUi();
        PlaceOnDisplays();
        Activate();
        OnSlideChanged();
        _displayWatch.Start();
        return true;
    }

    // ---- UI -------------------------------------------------------------------------------------

    private DeviceProfile Profile => _shell.Prefs.Profile == DeviceProfileKind.Smartboard ? DeviceProfile.Smartboard : DeviceProfile.Tablet;

    private void BuildUi()
    {
        _root.Children.Clear();
        RebuildCanvas();
        _interactCatcher.PointerReleased += (_, e) =>
        {
            var p = e.GetCurrentPoint(_interactCatcher);
            if (p.Properties.PointerUpdateKind == Microsoft.UI.Input.PointerUpdateKind.RightButtonReleased) Previous(); else Next();
        };
        _root.Children.Add(_interactCatcher);
        BuildToolbar();
        RegisterKeys();
    }

    private void RebuildCanvas()
    {
        if (_canvas is not null) _root.Children.Remove(_canvas);
        _canvas = new InkCanvasHost(EditorSession.ForLayer(_annotations.Layer), _shell.Prefs)
        {
            WorkspaceColor = Colors.Black,
            PageShadows = false,
        };
        _canvas.Backgrounds = _backgrounds;
        _canvas.SizeChanged += (_, _) => { FitSlide(); RequestFrame(); };
        _root.Children.Insert(0, _canvas);
        if (_tools is not null) { _tools = null; BuildToolbar(); }
        OnSlideChanged();
    }

    private void BuildToolbar()
    {
        if (_toolbarHost is not null) _root.Children.Remove(_toolbarHost);
        if (_collapsed is not null) _root.Children.Remove(_collapsed);
        var p = Profile;
        double b = p.ToolbarButtonSize, i = p.ToolbarIconSize;
        _tools = new InkTools(_canvas, _shell.Prefs, _root, _shell.SavePreferences, () => _shell.Prefs.ShowToolbarAtBottom);
        _inkTools = new EditorToolbar(_tools, p, _shell.Prefs.ToolbarScale, _shell.Prefs.ShowToolbarAtBottom, _shell.Prefs.Handedness == Handedness.Left, Array.Empty<ToolbarAction>()) { Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0) };
        _tools.Toolbar = _inkTools;

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        ToolButton T(string glyph, string name, Action<FrameworkElement> act, double scale = 1) { var t = new ToolButton(glyph, name, b * scale, i * scale); t.Click += (_, _) => act(t); row.Children.Add(t); return t; }
        T(Glyphs.Left, "Previous (←)", _ => Previous(), 1.15);
        _counter = Theme.Text("1 / 1", p.PanelTextSize, color: Theme.TextSecondary);
        var counterButton = new Button { Content = _counter, Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(10, 4, 10, 4) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(counterButton, "Go to slide");
        counterButton.Click += (_, _) => ShowSlidePicker(counterButton);
        row.Children.Add(counterButton);
        T(Glyphs.Right, "Next (→ or Space)", _ => Next(), 1.15);
        row.Children.Add(new Border { Width = 1, Height = b * 0.55, Margin = new Thickness(6, 0, 6, 0), Background = new SolidColorBrush(Theme.Divider) });
        _modeButton = T(Glyphs.Pen, "Annotate / interact with the slide (A)", _ => SetAnnotate(!_annotate));
        _modeButton.IsSelected = _annotate;
        row.Children.Add(_inkTools);
        T("", "Undo ink", _ => _canvas.Controller.PerformUndo());
        T("", "Clear this slide's ink", _ => { if (_annotations.ClearSlideCommand(_canvas.Controller.LockedPage ?? 0) is { } c) _canvas.Controller.Undo.Execute(c); });
        T("", "Hide / show ink", _ => { _annotations.Hidden = !_annotations.Hidden; ApplyInkVisibility(); });
        T(Glyphs.More, "More", ShowMore);
        T(Glyphs.Close, "End show (Esc)", _ => End());

        _toolbar = new Grid();
        _toolbar.Children.Add(new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Auto, VerticalScrollMode = ScrollMode.Disabled });
        var collapse = new ToolButton(Glyphs.Minimize, "Collapse toolbar", 32, 12) { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        collapse.Click += (_, _) => SetToolbarCollapsed(true);
        _toolbarHost = new Border
        {
            Child = new Grid { Children = { _toolbar, collapse } }, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(245, 255, 255, 255)),
            CornerRadius = new CornerRadius(p.ToolbarHeight / 2), Padding = new Thickness(12, 4, 36, 4), Margin = new Thickness(16),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = _shell.Prefs.ShowToolbarAtBottom ? VerticalAlignment.Bottom : VerticalAlignment.Top,
            Shadow = new ThemeShadow(), Translation = new Vector3(0, 0, 32), MaxWidth = 1600,
        };
        _root.Children.Add(_toolbarHost);
        var expand = new ToolButton(Glyphs.Pen, "Show toolbar", p.ToolbarButtonSize, p.ToolbarIconSize);
        expand.Click += (_, _) => SetToolbarCollapsed(false);
        _collapsed = new Border
        {
            Child = expand, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(235, 255, 255, 255)), CornerRadius = new CornerRadius(p.ToolbarButtonSize),
            Margin = new Thickness(16), Padding = new Thickness(4), Visibility = Visibility.Collapsed,
            HorizontalAlignment = _shell.Prefs.Handedness == Handedness.Left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            VerticalAlignment = _shell.Prefs.ShowToolbarAtBottom ? VerticalAlignment.Bottom : VerticalAlignment.Top,
        };
        _root.Children.Add(_collapsed);
        UpdateCounter();
    }

    private void SetToolbarCollapsed(bool collapsed)
    {
        _toolbarHost.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        _collapsed.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetAnnotate(bool on)
    {
        _annotate = on;
        _modeButton.IsSelected = on;
        _modeButton.SetGlyph(on ? Glyphs.Pen : "");
        // Interact: taps advance the show and never create ink.
        _interactCatcher.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (_inkTools is not null) _inkTools.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyInkVisibility()
    {
        _canvas.Opacity = 1;
        _canvas.Controller.Renderer.HiddenPage = null;
        // Hide by drawing only the background: easiest is a page with strokes hidden via renderer set.
        var page = CurrentPage;
        _canvas.Controller.Renderer.HiddenStrokes.Clear();
        if (_annotations.Hidden && page is not null)
        {
            _canvas.Controller.Renderer.HiddenPage = page.Id;
            foreach (var s in page.Strokes) _canvas.Controller.Renderer.HiddenStrokes.Add(s.Id);
        }
        _canvas.InvalidateDry();
    }

    private void ShowSlidePicker(FrameworkElement anchor)
    {
        var box = new NumberBox { Header = $"Go to slide (1–{_info.SlideCount})", Minimum = 1, Maximum = Math.Max(1, _info.SlideCount), Value = _info.Slide + 1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, Width = 220 };
        var fly = new Flyout { Content = box };
        box.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) fly.Hide(); };
        fly.Closed += (_, _) => { if (!double.IsNaN(box.Value)) GoTo((int)box.Value - 1); };
        fly.ShowAt(anchor);
    }

    private void ShowMore(FrameworkElement anchor)
    {
        var m = new MenuFlyout();
        Menus.Add(m, "Black screen (B)", "", () => SetBlank(Colors.Black));
        Menus.Add(m, "White screen (W)", "", () => SetBlank(Colors.White));
        Menus.Add(m, "Restart show", "", () => GoTo(0));
        m.Items.Add(new MenuFlyoutSeparator());
        Menus.Add(m, "Insert ink into this slide (keeps it in the presentation)", "", CommitInk);
        Menus.Add(m, "Clear all ink", Glyphs.Delete, () => { if (_annotations.ClearAllCommand() is { } c) _canvas.Controller.Undo.Execute(c); });
        Menus.Add(m, "Save annotated slides as a notebook", Glyphs.Notes, () => _ = SaveNotebookAsync());
        Menus.Add(m, "Export annotated PDF…", Glyphs.Pdf, () => _ = ExportPdfAsync());
        m.Items.Add(new MenuFlyoutSeparator());
        var toolbarPos = new ToggleMenuFlyoutItem { Text = "Toolbar at the bottom", IsChecked = _shell.Prefs.ShowToolbarAtBottom };
        toolbarPos.Click += (_, _) => { _shell.Prefs.ShowToolbarAtBottom = toolbarPos.IsChecked; _shell.SavePreferences(); BuildToolbar(); };
        m.Items.Add(toolbarPos);
        var finger = new ToggleMenuFlyoutItem { Text = "Draw with finger (board pens that act as touch)", IsChecked = _canvas.Controller.Router.Settings.TouchDraws };
        finger.Click += (_, _) => { _shell.Prefs.FingerDrawing = finger.IsChecked; _shell.SavePreferences(); _canvas.Controller.UpdateInputSettings(); };
        m.Items.Add(finger);
        if (_presenter is null && DisplayArea.FindAll().Count > 1)
            Menus.Add(m, "Open presenter view on the other display", "", () => OpenPresenter());
        m.ShowAt(anchor);
    }

    // ---- Navigation -------------------------------------------------------------------------------

    private Page? CurrentPage => _annotations.IndexOf(SlideIdAt(_info.Slide)) is var i and >= 0 ? _annotations.Layer.Pages[i] : null;

    private ulong SlideIdAt(int index)
    {
        var ids = _owner.Canvas.State.SlideIds;
        return index >= 0 && index < ids.Count ? ids[index] : 0;
    }

    public void Next() => Apply(_engine.ShowNext());
    public void Previous() => Apply(_engine.ShowPrevious());
    public void GoTo(int slide) => Apply(_engine.ShowGoTo(Math.Clamp(slide, 0, Math.Max(0, _info.SlideCount - 1))));

    private void Apply(ShowInfo info)
    {
        if (_backgrounds.Blank) { _backgrounds.Blank = false; _backgrounds.Refresh(); }
        bool slideChanged = info.Slide != _info.Slide;
        _info = info;
        if (info.Closed) { Close(); return; }
        if (slideChanged) OnSlideChanged();
        UpdateCounter();
        _presenter?.Update();
        RequestFrame();
    }

    private void OnSlideChanged()
    {
        if (_canvas is null) return;
        var page = CurrentPage;
        _backgrounds.Current = page;
        _canvas.Controller.LockedPage = page is null ? null : _annotations.Layer.Pages.ToList().IndexOf(page);
        _canvas.Controller.ClearSelection();
        FitSlide();
        ApplyInkVisibility();
        RequestFrame();
    }

    private void FitSlide()
    {
        if (_canvas is null || _canvas.ActualWidth < 2) return;
        _canvas.Controller.FitPage(0);
    }

    private void UpdateCounter()
    {
        if (_counter is null) return;
        _counter.Text = _info.Ended ? "End of show" : $"{_info.Slide + 1} / {_info.SlideCount}";
    }

    private void SetBlank(Windows.UI.Color c)
    {
        bool same = _backgrounds.Blank && _backgrounds.BlankColor == c;
        _backgrounds.Blank = !same;
        _backgrounds.BlankColor = c;
        _backgrounds.Refresh();
    }

    // ---- Frames ------------------------------------------------------------------------------------

    private void RequestFrame()
    {
        if (_rendering) { _renderAgain = true; return; }
        _ = RenderFrameAsync();
    }

    private async Task RenderFrameAsync()
    {
        if (_canvas is null || _canvas.Device is not { } device || _canvas.ActualWidth < 2) return;
        _rendering = true;
        try
        {
            var page = CurrentPage;
            float raster = (float)(_root.XamlRoot?.RasterizationScale ?? 1);
            var vp = _canvas.Controller.Renderer.Viewport;
            float pxPerMm = vp.Scale * raster;
            var size = page?.Size ?? new SizeMm(254, 142.9f);
            int w = Math.Clamp((int)(size.Width * pxPerMm), 64, 3840), h = Math.Clamp((int)(w * size.Height / size.Width), 36, 2160);
            var buf = new byte[w * h * 4];
            var result = await Task.Run(() => _engine.RenderShowFrame(buf, w, h, Math.Min(4, Environment.ProcessorCount)));
            if (result is null) return;
            var bmp = CanvasBitmap.CreateFromBytes(device, buf, w, h, DirectXPixelFormat.R8G8B8A8UIntNormalized, 96);
            _backgrounds.SetFrame(bmp);
            _presenter?.SetFrame(buf, w, h);
            var latest = _engine.ShowInfo;
            if (latest.Slide != _info.Slide || latest.Ended != _info.Ended) Apply(latest);
            if (result.Value.Animating) StartLoop(); else StopLoop();
            if (result.Value.Ended && !_ended) { _ended = true; UpdateCounter(); }
        }
        finally
        {
            _rendering = false;
            if (_renderAgain) { _renderAgain = false; RequestFrame(); }
        }
    }

    private void StartLoop()
    {
        if (_loopActive) return;
        _loopActive = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopLoop()
    {
        if (!_loopActive) return;
        _loopActive = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, object e) => RequestFrame();

    // ---- Keyboard & remotes ----------------------------------------------------------------------------

    private void RegisterKeys()
    {
        void K(VirtualKey key, Action a, VirtualKeyModifiers mods = VirtualKeyModifiers.None)
        {
            var acc = new KeyboardAccelerator { Key = key, Modifiers = mods };
            acc.Invoked += (_, e) => { a(); e.Handled = true; };
            _root.KeyboardAccelerators.Add(acc);
            _root.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        }
        // Presentation remotes send PageDown/PageUp (and often B, Esc, F5).
        foreach (var k in new[] { VirtualKey.Right, VirtualKey.Down, VirtualKey.Space, VirtualKey.PageDown, VirtualKey.Enter, VirtualKey.N }) K(k, Next);
        foreach (var k in new[] { VirtualKey.Left, VirtualKey.Up, VirtualKey.PageUp, VirtualKey.Back, VirtualKey.P }) K(k, Previous);
        K(VirtualKey.Home, () => GoTo(0));
        K(VirtualKey.End, () => GoTo(_info.SlideCount - 1));
        K(VirtualKey.B, () => SetBlank(Colors.Black));
        K((VirtualKey)190, () => SetBlank(Colors.Black)); // '.'
        K(VirtualKey.W, () => SetBlank(Colors.White));
        K((VirtualKey)188, () => SetBlank(Colors.White)); // ','
        K(VirtualKey.A, () => SetAnnotate(!_annotate));
        K(VirtualKey.E, () => _canvas.Controller.SetTool(_shell.Prefs.LastEraser));
        K(VirtualKey.Escape, End);
        K(VirtualKey.Z, () => _canvas.Controller.PerformUndo(), VirtualKeyModifiers.Control);
        K(VirtualKey.Y, () => _canvas.Controller.PerformRedo(), VirtualKeyModifiers.Control);
    }

    // ---- Displays ---------------------------------------------------------------------------------------

    private void PlaceOnDisplays()
    {
        var displays = DisplayArea.FindAll();
        var ownerDisplay = DisplayArea.GetFromWindowId(((MainWindow)_shell).AppWindow.Id, DisplayAreaFallback.Primary);
        _display = ownerDisplay;
        if (displays.Count > 1)
            for (int i = 0; i < displays.Count; i++)
                if (displays[i].DisplayId.Value != ownerDisplay.DisplayId.Value) { _display = displays[i]; break; }
        var b = _display.OuterBounds;
        if (_windowed)
        {
            var wa = _display.WorkArea;
            AppWindow.MoveAndResize(new RectInt32(wa.X + wa.Width / 8, wa.Y + wa.Height / 8, wa.Width * 3 / 4, wa.Height * 3 / 4));
        }
        else
        {
            AppWindow.MoveAndResize(b);
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        if (!_windowed && displays.Count > 1 && _shell.Prefs.PresenterViewOnSecondDisplay) OpenPresenter();
    }

    private void OpenPresenter()
    {
        _presenter = new PresenterWindow(this, _shell);
        _presenter.Closed += (_, _) => _presenter = null;
        _presenter.Activate();
        _presenter.Update();
    }

    /// <summary>Handles projector unplugging: fall back to a single display without losing the show.</summary>
    private void CheckDisplays()
    {
        var displays = DisplayArea.FindAll();
        bool showDisplayGone = _display is null || !Enumerable.Range(0, displays.Count).Any(i => displays[i].DisplayId.Value == _display.DisplayId.Value);
        if (!showDisplayGone) return;
        _presenter?.Close();
        _display = DisplayArea.Primary;
        AppWindow.MoveAndResize(_display.OuterBounds);
        if (!_windowed) AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        FitSlide();
    }

    // ---- Ink persistence -----------------------------------------------------------------------------

    private void CommitInk()
    {
        int index = _canvas.Controller.LockedPage ?? -1;
        try
        {
            var cmd = _annotations.CommitToPresentation(_engine, index);
            if (cmd is null) return;
            cmd.Do(_annotations.Layer);
            _owner.Canvas.Refresh();
            _ = _engine.ShowGoTo(_info.Slide); // re-enter the slide so the show includes the new ink shapes
            RequestFrame();
        }
        catch (Exception ex) { Log.Error("Committing ink failed", ex); }
    }

    private async Task SaveNotebookAsync()
    {
        using var snap = _engine.Snapshot();
        if (snap is null) return;
        var (doc, assets) = await Task.Run(() => _annotations.BuildNotebook(snap));
        var lib = _shell.Library;
        var folder = Path.Combine(lib.Root, "Annotated slides");
        Directory.CreateDirectory(folder);
        await Task.Run(() =>
        {
            var file = NativeWrite.Storage.NoteFile.Create(NativeWrite.Storage.NoteLibrary.UniquePath(folder, doc.Title), doc);
            try
            {
                foreach (var (id, png) in assets) file.PutAsset(png, "image/png", 0, 0);
                doc.MarkAllDirty();
                file.Save(doc.TakeSnapshot(true));
            }
            finally { file.Dispose(); }
        });
        Toast("Saved to your library in “Annotated slides”");
    }

    private async Task ExportPdfAsync()
    {
        var path = await Pickers.PickSaveAsync(WinRT.Interop.WindowNative.GetWindowHandle(this), _annotations.Title + " (annotated)", "PDF document", ".pdf");
        if (path is null) return;
        using var snap = _engine.Snapshot();
        if (snap is null) return;
        await Task.Run(() => { using var fs = File.Create(path); _annotations.ExportPdf(snap, fs); });
        Toast("Annotated PDF exported");
    }

    private void Toast(string text)
    {
        var bar = new InfoBar { Message = text, IsOpen = true, Severity = InfoBarSeverity.Success, Margin = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        _root.Children.Add(bar);
        var t = _root.DispatcherQueue.CreateTimer();
        t.Interval = TimeSpan.FromSeconds(3);
        t.IsRepeating = false;
        t.Tick += (_, _) => _root.Children.Remove(bar);
        t.Start();
    }

    // ---- End ---------------------------------------------------------------------------------------------

    public void End() => Close();

    private void Cleanup()
    {
        StopLoop();
        _displayWatch.Stop();
        _annotations.LayerReplaced -= RebuildCanvas;
        _presenter?.Close();
        _engine.EndShow();
        _owner.Canvas.Refresh();
        if (_annotations.HasInk) _owner.Toast("Your slide-show ink is kept for this session. Use Present ▸ More to save it.");
    }
}
