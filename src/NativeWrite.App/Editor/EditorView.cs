using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NativeWrite.App.Controls;
using NativeWrite.App.Panels;
using NativeWrite.App.Services;
using NativeWrite.App.Shell;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Imaging;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Profiles;
using NativeWrite.Core.Settings;
using Windows.System;

namespace NativeWrite.App.Editor;

/// <summary>
/// Editor screen: slim document header, white handwriting toolbar, dominant paper canvas.
/// Contextual settings open as floating panels over the document.
/// </summary>
public sealed class EditorView : Grid
{
    private readonly IShell _shell;
    private readonly EditorSession _session;
    private readonly InkCanvasHost _canvas;
    private EditorToolbar _toolbar = null!;
    private readonly Grid _header;
    private readonly TextBox _title;
    private readonly Border _pageIndicator;
    private readonly TextBlock _pageText;
    private readonly Popup _selectionPopup = new() { IsLightDismissEnabled = false };
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _indicatorTimer;
    private FloatingPanel? _openPanel;
    private bool _teaching;
    private Border? _exitTeaching;

    public EditorView(IShell shell, EditorSession session)
    {
        _shell = shell;
        _session = session;
        Background = new SolidColorBrush(Theme.Workspace);
        _canvas = new InkCanvasHost(session, shell.Prefs);
        Controller.ToolChanged += () => _toolbar.Refresh();
        Controller.Undo.StateChanged += () => _toolbar.Refresh();
        Controller.Session.AutoSaver.SaveFailed += ex => DispatcherQueue.TryEnqueue(() => ShowToast("Couldn't save — retrying. " + ex.Message));

        // Header: back, editable title, drag area, document actions, overflow.
        _header = new Grid { Background = new SolidColorBrush(Theme.Surface), Padding = new Thickness(4, 0, 0, 0) };
        _title = new TextBox
        {
            Text = session.Document.Title, FontSize = 16, BorderThickness = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center, MinWidth = 120, MaxWidth = 420, Padding = new Thickness(6, 4, 6, 4),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_title, "Note title");
        _title.LostFocus += (_, _) => CommitTitle();
        _title.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { CommitTitle(); _canvas.Focus(FocusState.Programmatic); e.Handled = true; } };

        _pageText = Theme.Text("1 / 1", 13, color: Theme.TextSecondary);
        _pageIndicator = new Border
        {
            Child = _pageText, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(235, 255, 255, 255)),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(16),
            VerticalAlignment = VerticalAlignment.Bottom, BorderBrush = new SolidColorBrush(Theme.Divider), BorderThickness = new Thickness(1),
            HorizontalAlignment = shell.Prefs.Handedness == Handedness.Left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            IsHitTestVisible = false, Opacity = 0.9,
        };
        _indicatorTimer = DispatcherQueue.CreateTimer();
        _indicatorTimer.Interval = TimeSpan.FromSeconds(2.5);
        _indicatorTimer.Tick += (_, _) => { _pageIndicator.Opacity = 0.45; _indicatorTimer.Stop(); };

        _canvas.PageChanged += (cur, count) =>
        {
            _pageText.Text = $"{cur + 1} / {count}";
            _pageIndicator.Opacity = 0.95;
            _indicatorTimer.Stop(); _indicatorTimer.Start();
        };
        _canvas.SelectionMenuRequested += ShowSelectionMenu;
        _canvas.SelectionMenuDismissed += () => _selectionPopup.IsOpen = false;
        _canvas.PasteMenuRequested += ShowPasteMenu;

        BuildHeader();
        Rebuild();
        RegisterShortcuts();
        Loaded += (_, _) =>
        {
            _shell.SetTitleBarDragRegion(_dragRegion!);
            _canvas.Focus(FocusState.Programmatic);
            _pageText.Text = $"{Controller.CurrentPageIndex + 1} / {session.Document.Pages.Count}";
        };
    }

    public EditorController Controller => _canvas.Controller;
    public AppPreferences Prefs => _shell.Prefs;
    public EditorSession Session => _session;
    private DeviceProfile Profile => _teaching ? DeviceProfile.Smartboard : DeviceProfile.For(Prefs.Profile);
    private FrameworkElement? _dragRegion;

    private void BuildHeader()
    {
        var p = DeviceProfile.For(Prefs.Profile);
        double size = p.HeaderHeight;
        _header.Height = size;
        _header.ColumnDefinitions.Clear();
        _header.Children.Clear();
        foreach (var w in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(_shell.CaptionButtonsWidth) })
            _header.ColumnDefinitions.Add(new ColumnDefinition { Width = w });

        var back = new ToolButton(Glyphs.Back, "Back to notes", size - 6, 16);
        back.Click += async (_, _) => await _shell.ShowLibraryAsync();
        _header.Children.Add(back);
        Grid.SetColumn(_title, 1);
        _header.Children.Add(_title);

        _dragRegion = new Border { Background = new SolidColorBrush(Colors.Transparent) };
        Grid.SetColumn(_dragRegion, 2);
        _header.Children.Add(_dragRegion);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var teach = new ToolButton(Glyphs.FullScreen, "Teaching mode (F11)", size - 8, 15);
        teach.Click += (_, _) => SetTeachingMode(true);
        var pages = new ToolButton(Glyphs.Pages, "Pages", size - 8, 15);
        pages.Click += (_, _) => ShowPageOverview();
        var share = new ToolButton(Glyphs.Share, "Export", size - 8, 15);
        share.Click += (_, _) => ShowExportMenu(share);
        var more = new ToolButton(Glyphs.More, "More", size - 8, 15);
        more.Click += (_, _) => ShowHeaderOverflow(more);
        actions.Children.Add(teach); actions.Children.Add(pages); actions.Children.Add(share); actions.Children.Add(more);
        Grid.SetColumn(actions, 3);
        _header.Children.Add(actions);
    }

    /// <summary>(Re)builds the layout for the current profile / teaching mode.</summary>
    private void Rebuild()
    {
        Children.Clear();
        RowDefinitions.Clear();
        var profile = Profile;
        bool bottom = _teaching || (Prefs.ToolbarPlacement ?? profile.Toolbar) == ToolbarPlacement.Bottom;
        _toolbar = new EditorToolbar(this, profile, Prefs.ToolbarScale, bottom, Prefs.Handedness == Handedness.Left);

        // Re-parenting: an element can only have one parent.
        if (_canvas.Parent is Panel oldCanvasParent) oldCanvasParent.Children.Remove(_canvas);
        if (_pageIndicator.Parent is Panel oldIndicatorParent) oldIndicatorParent.Children.Remove(_pageIndicator);
        var canvasArea = new Grid();
        canvasArea.Children.Add(_canvas);
        canvasArea.Children.Add(_pageIndicator);
        if (_teaching)
        {
            var exit = new ToolButton(Glyphs.ExitFullScreen, "Exit teaching mode (Esc)", 48, 18);
            exit.Click += (_, _) => SetTeachingMode(false);
            _exitTeaching = new Border
            {
                Child = exit, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(230, 255, 255, 255)), CornerRadius = new CornerRadius(14),
                Margin = new Thickness(16), HorizontalAlignment = Prefs.Handedness == Handedness.Left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top, BorderBrush = new SolidColorBrush(Theme.Divider), BorderThickness = new Thickness(1),
            };
            canvasArea.Children.Add(_exitTeaching);
        }

        var rows = new List<UIElement>();
        if (!_teaching) rows.Add(_header);
        if (!bottom) rows.Add(_toolbar);
        rows.Add(canvasArea);
        if (bottom) rows.Add(_toolbar);
        for (int i = 0; i < rows.Count; i++)
        {
            RowDefinitions.Add(new RowDefinition { Height = rows[i] == canvasArea ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            SetRow((FrameworkElement)rows[i], i);
            Children.Add(rows[i]);
        }
        _toolbar.Refresh();
    }

    public void SetTeachingMode(bool on)
    {
        if (_teaching == on) return;
        _teaching = on;
        _shell.SetFullScreen(on);
        Rebuild();
        if (!on) _shell.SetTitleBarDragRegion(_dragRegion!);
    }

    private void CommitTitle()
    {
        var newTitle = _title.Text.Trim();
        if (newTitle.Length == 0 || newTitle == _session.Document.Title) { _title.Text = _session.Document.Title; return; }
        try
        {
            var target = NativeWrite.Storage.NoteLibrary.UniquePath(Path.GetDirectoryName(_session.Path)!, newTitle, except: _session.Path);
            _session.File.MoveTo(target);
            _session.Document.Rename(Path.GetFileNameWithoutExtension(target));
            _title.Text = _session.Document.Title;
            Prefs.LastOpenNotePath = target;
            _shell.SavePreferences();
        }
        catch (Exception ex)
        {
            Log.Error("Rename failed", ex);
            _title.Text = _session.Document.Title;
            ShowToast("Couldn't rename the note: " + ex.Message);
        }
    }

    // ---- Tools -------------------------------------------------------------------------------

    internal void OnToolButton(ToolKind kind, ToolButton button)
    {
        var c = Controller;
        bool isCurrent = kind switch
        {
            ToolKind.Ballpoint => c.ActiveTool is ToolKind.Ballpoint or ToolKind.Fountain or ToolKind.Pencil or ToolKind.Marker,
            ToolKind.StrokeEraser => c.ActiveTool.IsEraser(),
            _ => c.ActiveTool == kind,
        };
        if (isCurrent)
        {
            // Second tap on the selected tool opens its settings, as on Samsung Notes.
            switch (kind)
            {
                case ToolKind.Ballpoint: OpenPanel(new PenPanel(this, highlighter: false), button); break;
                case ToolKind.Highlighter: OpenPanel(new PenPanel(this, highlighter: true), button); break;
                case ToolKind.StrokeEraser: OpenPanel(new EraserPanel(this), button); break;
                case ToolKind.Lasso: OpenPanel(new LassoPanel(this), button); break;
            }
            return;
        }
        c.SetTool(kind switch
        {
            ToolKind.Ballpoint => Prefs.LastPenTool is ToolKind.Highlighter ? ToolKind.Ballpoint : Prefs.LastPenTool,
            ToolKind.StrokeEraser => Prefs.LastEraser,
            _ => kind,
        });
        _shell.SavePreferences();
    }

    private ToolKind CurrentInkTool => Controller.ActiveTool.IsInkTool() ? Controller.ActiveTool : Prefs.LastPenTool;

    internal void OnQuickColor(ArgbColor color)
    {
        var tool = CurrentInkTool;
        var s = Prefs.GetTool(tool);
        Prefs.Tools[tool] = s with { Color = color };
        if (!Controller.ActiveTool.IsInkTool()) Controller.SetTool(tool);
        _toolbar.Refresh();
        _shell.SavePreferences();
    }

    internal void EditQuickColor(int index, FrameworkElement anchor)
    {
        var picker = new ColorPicker { Color = Prefs.QuickColors[index].ToColor(), IsAlphaEnabled = false, IsMoreButtonVisible = false, ColorSpectrumShape = ColorSpectrumShape.Ring };
        var flyout = new Flyout { Content = picker };
        flyout.Closed += (_, _) =>
        {
            Prefs.QuickColors[index] = picker.Color.ToArgb();
            _toolbar.RefreshSwatch(index, picker.Color);
            OnQuickColor(Prefs.QuickColors[index]);
        };
        flyout.ShowAt(anchor);
    }

    internal void OnWidthPreset(float mm)
    {
        var tool = CurrentInkTool;
        var s = Prefs.GetTool(tool);
        float w = tool == ToolKind.Highlighter ? mm * 6 : mm;
        Prefs.Tools[tool] = s with { WidthMm = w };
        if (!Controller.ActiveTool.IsInkTool()) Controller.SetTool(tool);
        _toolbar.Refresh();
        _shell.SavePreferences();
    }

    internal void ToolSettingsChanged()
    {
        _toolbar.Refresh();
        _shell.SavePreferences();
    }

    internal void OpenPanel(FloatingPanel panel, FrameworkElement anchor, bool centered = false)
    {
        _openPanel?.Hide();
        _openPanel = panel;
        panel.Closed += () => { if (_openPanel == panel) _openPanel = null; _canvas.Focus(FocusState.Programmatic); };
        bool bottom = _teaching || (Prefs.ToolbarPlacement ?? Profile.Toolbar) == ToolbarPlacement.Bottom;
        if (centered) panel.ShowCentered(this); else panel.ShowAt(anchor, preferAbove: bottom);
    }

    internal void ShowNoteStyle(FrameworkElement anchor) => OpenPanel(new NoteStylePanel(this), anchor);
    internal void ShowPageSettings(FrameworkElement anchor) => OpenPanel(new PageSettingsPanel(this), anchor);
    internal void ShowPageOverview() => OpenPanel(new PageOverviewPanel(this, _canvas.Device), this, centered: true);

    internal void SavePreferences() => _shell.SavePreferences();
    internal IShell Shell => _shell;
    internal InkCanvasHost Canvas => _canvas;

    internal void ShowToolbarOverflow(FrameworkElement anchor)
    {
        var m = new MenuFlyout();
        Add(m, "Add page after this one", Glyphs.Add, () => Controller.AddPage());
        Add(m, "Erase all on this page", Glyphs.Eraser, () => Controller.EraseAllOnPage());
        m.Items.Add(new MenuFlyoutSeparator());
        Add(m, "Fit to width", Glyphs.Zoom, () => Controller.FitWidth());
        Add(m, "Fit page", Glyphs.Page, () => Controller.FitPage());
        Add(m, "Teaching mode", Glyphs.FullScreen, () => SetTeachingMode(true));
        m.Items.Add(new MenuFlyoutSeparator());
        Add(m, Controller.Router.Settings.TouchDraws ? "Turn off finger drawing" : "Draw with finger", Glyphs.Pen, () =>
        {
            Prefs.FingerDrawing = !Controller.Router.Settings.TouchDraws;
            Controller.UpdateInputSettings();
            _shell.SavePreferences();
            ShowToast(Prefs.FingerDrawing == true ? "Finger drawing on — use two fingers to scroll and zoom" : "Finger drawing off — one finger scrolls");
        });
        m.ShowAt(anchor);
    }

    private void ShowHeaderOverflow(FrameworkElement anchor)
    {
        var m = new MenuFlyout();
        Add(m, "Note style", Glyphs.Style, () => ShowNoteStyle(anchor));
        Add(m, "Page settings", Glyphs.Page, () => ShowPageSettings(anchor));
        Add(m, "Pages", Glyphs.Pages, ShowPageOverview);
        m.Items.Add(new MenuFlyoutSeparator());
        Add(m, "Capture screen", Glyphs.Camera, RequestScreenCapture);
        Add(m, "Insert image…", Glyphs.Picture, async () => await InsertImageFromFileAsync());
        m.Items.Add(new MenuFlyoutSeparator());
        Add(m, "Show in File Explorer", Glyphs.Folder, () => Platform.ShellIntegration.RevealInExplorer(_session.Path));
        Add(m, "Performance overlay", Glyphs.Zoom, () => { Prefs.ShowPerformanceOverlay = !Prefs.ShowPerformanceOverlay; _shell.SavePreferences(); PerfOverlay.Toggle(this, Prefs.ShowPerformanceOverlay); });
        Add(m, "Settings", Glyphs.Settings, _shell.ShowSettings);
        m.ShowAt(anchor);
    }

    private void ShowExportMenu(FrameworkElement anchor)
    {
        var m = new MenuFlyout();
        Add(m, "Export as PDF…", Glyphs.Pdf, async () => await ExportService.ExportPdfAsync(this));
        Add(m, "Export this page as PNG…", Glyphs.Image, async () => await ExportService.ExportPngAsync(this, Controller.CurrentPageIndex));
        Add(m, "Save a copy (.nwnote)…", Glyphs.Save, async () => await ExportService.SaveCopyAsync(this));
        m.ShowAt(anchor);
    }

    internal static void Add(MenuFlyout m, string text, string glyph, Action action)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph, FontFamily = Theme.Icons } };
        item.Click += (_, _) => action();
        m.Items.Add(item);
    }

    // ---- Selection menu --------------------------------------------------------------------

    private void ShowSelectionMenu(RectF screen, SelectionInfo info)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        double s = Profile.ToolbarButtonSize;
        void B(string glyph, string name, Action a)
        {
            var b = new ToolButton(glyph, name, s, 16);
            b.Click += (_, _) => a();
            bar.Children.Add(b);
        }
        if (info.Cropping)
        {
            B(Glyphs.Check, "Done cropping", Controller.CommitCrop);
        }
        else
        {
            if (info.ImageCount > 0) B(info.AnyLocked ? Glyphs.Unlock : Glyphs.Lock, info.AnyLocked ? "Unlock" : "Lock in place", Controller.ToggleLockSelection);
            if (!info.AnyLocked)
            {
                if (info.SingleImage) B(Glyphs.Crop, "Crop", Controller.BeginCrop);
                B(Glyphs.Copy, "Copy", Controller.CopySelection);
                B(Glyphs.Cut, "Cut", Controller.CutSelection);
                B(Glyphs.Duplicate, "Duplicate", Controller.DuplicateSelection);
                B(Glyphs.Delete, "Delete", Controller.DeleteSelection);
            }
        }
        var card = new Border
        {
            Child = bar, Background = new SolidColorBrush(Theme.Surface), CornerRadius = new CornerRadius(s / 2 + 4), Padding = new Thickness(6, 4, 6, 4),
            BorderBrush = new SolidColorBrush(Theme.Divider), BorderThickness = new Thickness(1), Shadow = new ThemeShadow(), Translation = new Vector3(0, 0, 24),
        };
        _selectionPopup.Child = card;
        _selectionPopup.XamlRoot = XamlRoot;
        card.Measure(new Windows.Foundation.Size(2000, 200));
        var origin = _canvas.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
        double x = origin.X + screen.Center.X - card.DesiredSize.Width / 2;
        double y = origin.Y + screen.Top - card.DesiredSize.Height - 18;
        if (y < origin.Y + 4) y = origin.Y + screen.Bottom + 18;
        _selectionPopup.HorizontalOffset = Math.Clamp(x, 8, Math.Max(8, ActualWidth - card.DesiredSize.Width - 8));
        _selectionPopup.VerticalOffset = Math.Clamp(y, 8, Math.Max(8, ActualHeight - card.DesiredSize.Height - 8));
        _selectionPopup.IsOpen = true;
    }

    private void ShowPasteMenu(Vector2 at)
    {
        var m = new MenuFlyout();
        Add(m, "Paste", Glyphs.Paste, () => Controller.Paste(at));
        m.ShowAt(_canvas, new Windows.Foundation.Point(at.X, at.Y));
    }

    // ---- Images & capture -------------------------------------------------------------------

    internal async Task InsertImageFromFileAsync()
    {
        var file = await Pickers.PickImageAsync(_shell.Hwnd);
        if (file is null) return;
        var bytes = await File.ReadAllBytesAsync(file);
        await InsertImageBytesAsync(bytes, locked: false, layout: ScreenshotLayout.FitToA4);
    }

    internal async Task InsertImageBytesAsync(byte[] bytes, bool locked, ScreenshotLayout layout, NativeWrite.Core.Document.Page? page = null)
    {
        var mime = ImageFormat.DetectMime(bytes);
        int w, h;
        if (!PngEncoder.TryReadSize(bytes, out w, out h) && !ImageFormat.TryReadJpegSize(bytes, out w, out h, out _))
        {
            (w, h) = await ImageProbe.GetSizeAsync(bytes);
        }
        if (w <= 0 || h <= 0) { ShowToast("That image format isn't supported."); return; }
        await Controller.InsertImageAsync(bytes, mime, w, h, locked, layout, page);
    }

    internal void RequestScreenCapture() => _shell.LaunchCapture(null);

    private async Task PasteFromClipboardAsync()
    {
        if (Controller.CanPaste) { Controller.Paste(); return; }
        var bytes = await ClipboardImages.TryGetImageAsync();
        if (bytes is not null) await InsertImageBytesAsync(bytes, locked: false, layout: ScreenshotLayout.FitToA4);
    }

    // ---- Keyboard ---------------------------------------------------------------------------

    private void RegisterShortcuts()
    {
        void K(VirtualKey key, VirtualKeyModifiers mods, Action a)
        {
            var acc = new KeyboardAccelerator { Key = key, Modifiers = mods };
            acc.Invoked += (_, e) =>
            {
                if (FocusManager.GetFocusedElement(XamlRoot) is TextBox && mods == VirtualKeyModifiers.None) return;
                a(); e.Handled = true;
            };
            KeyboardAccelerators.Add(acc);
        }
        var ctrl = VirtualKeyModifiers.Control;
        K(VirtualKey.Z, ctrl, Controller.PerformUndo);
        K(VirtualKey.Y, ctrl, Controller.PerformRedo);
        K(VirtualKey.Z, ctrl | VirtualKeyModifiers.Shift, Controller.PerformRedo);
        K(VirtualKey.P, VirtualKeyModifiers.None, () => Controller.SetTool(Prefs.LastPenTool));
        K(VirtualKey.H, VirtualKeyModifiers.None, () => Controller.SetTool(ToolKind.Highlighter));
        K(VirtualKey.E, VirtualKeyModifiers.None, () => Controller.SetTool(Prefs.LastEraser));
        K(VirtualKey.L, VirtualKeyModifiers.None, () => Controller.SetTool(ToolKind.Lasso));
        K(VirtualKey.Delete, VirtualKeyModifiers.None, Controller.DeleteSelection);
        K(VirtualKey.C, ctrl, Controller.CopySelection);
        K(VirtualKey.X, ctrl, Controller.CutSelection);
        K(VirtualKey.D, ctrl, Controller.DuplicateSelection);
        K(VirtualKey.V, ctrl, () => _ = PasteFromClipboardAsync());
        K((VirtualKey)187, ctrl, () => Controller.ZoomBy(1.25f));  // Ctrl + '='
        K((VirtualKey)189, ctrl, () => Controller.ZoomBy(0.8f));   // Ctrl + '-'
        K(VirtualKey.Add, ctrl, () => Controller.ZoomBy(1.25f));
        K(VirtualKey.Subtract, ctrl, () => Controller.ZoomBy(0.8f));
        K(VirtualKey.Number0, ctrl, () => Controller.FitWidth());
        K(VirtualKey.Number1, ctrl, Controller.FitPage);
        K(VirtualKey.PageDown, VirtualKeyModifiers.None, () => Controller.GoToPage(Controller.CurrentPageIndex + 1));
        K(VirtualKey.PageUp, VirtualKeyModifiers.None, () => Controller.GoToPage(Controller.CurrentPageIndex - 1));
        K(VirtualKey.Home, ctrl, () => Controller.GoToPage(0));
        K(VirtualKey.End, ctrl, () => Controller.GoToPage(int.MaxValue));
        K(VirtualKey.Enter, ctrl, () => Controller.AddPage());
        K(VirtualKey.F11, VirtualKeyModifiers.None, () => SetTeachingMode(!_teaching));
        K(VirtualKey.Escape, VirtualKeyModifiers.None, () => { if (_teaching) SetTeachingMode(false); else Controller.ClearSelection(); });
        K(VirtualKey.E, ctrl, () => _ = ExportService.ExportPdfAsync(this));
        K(VirtualKey.S, ctrl | VirtualKeyModifiers.Shift, RequestScreenCapture);
        K(VirtualKey.F12, ctrl | VirtualKeyModifiers.Shift, () => PerfOverlay.Toggle(this, Prefs.ShowPerformanceOverlay = !Prefs.ShowPerformanceOverlay));
    }

    // ---- Feedback ---------------------------------------------------------------------------

    public void ShowToast(string message)
    {
        var bar = new InfoBar { Message = message, IsOpen = true, Severity = InfoBarSeverity.Informational, IsClosable = true, Margin = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, MaxWidth = 560 };
        SetRowSpan(bar, Math.Max(1, RowDefinitions.Count));
        Children.Add(bar);
        var t = DispatcherQueue.CreateTimer();
        t.Interval = TimeSpan.FromSeconds(4);
        t.IsRepeating = false;
        t.Tick += (_, _) => Children.Remove(bar);
        t.Start();
    }

    public void OnClosing()
    {
        _openPanel?.Hide();
        _selectionPopup.IsOpen = false;
        PerfOverlay.Toggle(this, false);
    }
}
