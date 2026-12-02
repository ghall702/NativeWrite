using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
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
using NativeWrite.Pdf;
using NativeWrite.Pdf.Editing;
using NativeWrite.Pdf.Documents;
using Windows.System;
using RectF = NativeWrite.Core.Geometry.RectF;
using Page = NativeWrite.Core.Document.Page;

namespace NativeWrite.App.Pdf;

/// <summary>
/// NativeWrite PDF: opens straight onto the document; pen writes on the page (pen-first, palm
/// rejection, finger scrolling — the notebook ink stack), text can be selected, searched and
/// marked up, and everything saves into the PDF as standard annotations.
/// </summary>
public sealed class PdfView : Grid, IDocumentView, IExternalTool
{
    private readonly IShell _shell;
    private readonly PdfSession _session;
    private readonly InkCanvasHost _canvas;
    private readonly PdfPageBackgrounds _backgrounds;
    private readonly InkTools _tools;
    private readonly EditorToolbar _toolbar;
    private readonly Grid _header;
    private readonly Grid _body;
    private readonly Border _sidebar;
    private readonly StackPanel _thumbs = new() { Spacing = 10 };
    private readonly ScrollViewer _thumbScroll;
    private readonly StackPanel _outline = new() { Spacing = 2 };
    private readonly TextBlock _pageText;
    private readonly TextBlock _zoomText;
    private readonly ToolButton _saveButton;
    private readonly Border _searchCard;
    private readonly TextBox _searchBox;
    private readonly TextBlock _searchCount;
    private readonly Popup _selectionPopup = new();
    private readonly List<PdfSearchHit> _hits = new();
    private int _hitIndex = -1;
    private CancellationTokenSource? _searchCts;
    private readonly Dictionary<int, IReadOnlyList<PdfCharMm>> _charsCache = new();
    private readonly Dictionary<int, IReadOnlyList<PdfLinkMm>> _linksCache = new();
    private (int Page, int Start, int End)? _textSel;
    private bool _toolbarVisible;
    private bool _reading;
    private readonly long _openedAt = Environment.TickCount64;

    public PdfView(IShell shell, PdfSession session, double openMs)
    {
        _shell = shell;
        _session = session;
        Background = new SolidColorBrush(Theme.Workspace);
        var profile = DeviceProfile.For(shell.Prefs.Profile);

        _canvas = new InkCanvasHost(EditorSession.ForLayer(session.Layer), shell.Prefs);
        _backgrounds = new PdfPageBackgrounds(session, DispatcherQueue);
        _backgrounds.FirstPixels += _ =>
        {
            var ms = Environment.TickCount64 - _openedAt + openMs;
            Log.Info($"PDF first page shown {ms:0} ms after open request (parse {openMs:0} ms) — {session.Title}, {session.Document.PageCount} pages");
        };
        _canvas.Backgrounds = _backgrounds;
        _canvas.Controller.ExternalTool = this;
        _canvas.Controller.TapInterceptor = OnTap;
        _canvas.Controller.ExtraWetDraw = DrawOverlays;
        _canvas.PageChanged += OnPageChanged;
        _canvas.SelectionMenuDismissed += () => { };

        _tools = new InkTools(_canvas, shell.Prefs, this, shell.SavePreferences, () => false);
        _toolbar = new EditorToolbar(_tools, profile, shell.Prefs.ToolbarScale, false, shell.Prefs.Handedness == Handedness.Left, new[]
        {
            new ToolbarAction("", "Select text (T)", _ => _canvas.Controller.SetTool(ToolKind.TextSelect)),
            new ToolbarAction(Glyphs.Search, "Search (Ctrl+F)", _ => ToggleSearch(true)),
            new ToolbarAction(Glyphs.Pages, "Pages", _ => ToggleSidebar()),
        });
        _tools.Toolbar = _toolbar;
        _canvas.Controller.ToolChanged += () => _toolbar.Refresh();
        _canvas.Controller.Undo.StateChanged += () => { _toolbar.Refresh(); RefreshSaveState(); };
        session.Layer.Changed += _ => RefreshSaveState();
        _autosave = new PdfAutoSaver(session, DispatcherQueue, shell.Prefs.AutoSavePdfs);
        _autosave.StatusChanged += OnSaveStatus;

        // ---- Header ----
        _header = new Grid { Height = profile.HeaderHeight, Background = new SolidColorBrush(Theme.Surface), Padding = new Thickness(4, 0, 0, 0) };
        foreach (var w in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(shell.CaptionButtonsWidth) })
            _header.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        double hb = profile.HeaderHeight - 8;
        var back = new ToolButton(Glyphs.Back, "Back", hb, 16);
        back.Click += async (_, _) => await _shell.ShowLibraryAsync();
        _header.Children.Add(back);
        var title = Theme.Text(session.Title, 16);
        title.Margin = new Thickness(8, 0, 12, 0);
        title.MaxWidth = 420;
        ToolTipService.SetToolTip(title, session.Path);
        _saveStatus = Theme.Text("", 12, color: Theme.TextSecondary);
        _saveStatus.VerticalAlignment = VerticalAlignment.Center;
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { title, _saveStatus } };
        SetColumn(titleRow, 1);
        _header.Children.Add(titleRow);
        var drag = new Border { Background = new SolidColorBrush(Colors.Transparent) };
        SetColumn(drag, 2);
        _header.Children.Add(drag);
        Loaded += (_, _) => _shell.SetTitleBarDragRegion(drag);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        _pageText = Theme.Text("1 / 1", 13, color: Theme.TextSecondary);
        var pageButton = new Button { Content = _pageText, Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(10, 4, 10, 4) };
        ToolTipService.SetToolTip(pageButton, "Go to page");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pageButton, "Go to page");
        pageButton.Click += (_, _) => ShowGoToPage(pageButton);
        var zoomOut = new ToolButton("", "Zoom out (Ctrl+-)", hb, 14);
        zoomOut.Click += (_, _) => _canvas.Controller.ZoomBy(0.8f);
        _zoomText = Theme.Text("100%", 12, color: Theme.TextSecondary);
        _zoomText.Width = 44;
        _zoomText.TextAlignment = TextAlignment.Center;
        var zoomIn = new ToolButton("", "Zoom in (Ctrl+=)", hb, 14);
        zoomIn.Click += (_, _) => _canvas.Controller.ZoomBy(1.25f);
        var fitW = new ToolButton("", "Fit width (Ctrl+0)", hb, 14);
        fitW.Click += (_, _) => _canvas.Controller.FitWidth();
        var fitP = new ToolButton("", "Fit page (Ctrl+1)", hb, 14);
        fitP.Click += (_, _) => _canvas.Controller.FitPage();
        var search = new ToolButton(Glyphs.Search, "Search (Ctrl+F)", hb, 14);
        search.Click += (_, _) => ToggleSearch(_searchCard!.Visibility != Visibility.Visible);
        var sidebar = new ToolButton(Glyphs.Pages, "Thumbnails and outline", hb, 14);
        sidebar.Click += (_, _) => ToggleSidebar();
        var annotate = new ToolButton(Glyphs.Pen, "Handwriting tools", hb, 14);
        annotate.Click += (_, _) => { SetToolbarVisible(!_toolbarVisible); annotate.IsSelected = _toolbarVisible; };
        _saveButton = new ToolButton(Glyphs.Save, "Save (Ctrl+S)", hb, 14) { IsEnabled = false };
        _saveButton.Click += async (_, _) => await SaveAsync();
        var more = new ToolButton(Glyphs.More, "More", hb, 14);
        more.Click += (_, _) => ShowMore(more);
        foreach (var e in new UIElement[] { pageButton, zoomOut, _zoomText, zoomIn, fitW, fitP, search, sidebar, annotate, _saveButton, more }) actions.Children.Add(e);
        SetColumn(actions, 3);
        _header.Children.Add(actions);

        // ---- Sidebar (thumbnails / outline) ----
        var tabs = new PillTabs(new[] { "Pages", "Outline" }, 13);
        _thumbScroll = new ScrollViewer { Content = _thumbs, Padding = new Thickness(12), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _thumbScroll.ViewChanged += (_, _) => RealizeThumbnails();
        var outlineScroll = new ScrollViewer { Content = _outline, Padding = new Thickness(8), Visibility = Visibility.Collapsed };
        tabs.SelectionChanged += i => { _thumbScroll.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed; outlineScroll.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed; if (i == 1) BuildOutline(); };
        var sideGrid = new Grid { RowSpacing = 6, Padding = new Thickness(0, 10, 0, 0) };
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        tabs.HorizontalAlignment = HorizontalAlignment.Center;
        sideGrid.Children.Add(tabs);
        SetRow(_thumbScroll, 1); sideGrid.Children.Add(_thumbScroll);
        SetRow(outlineScroll, 1); sideGrid.Children.Add(outlineScroll);
        _sidebar = new Border
        {
            Width = 200, Background = new SolidColorBrush(Theme.Surface), BorderBrush = new SolidColorBrush(Theme.Divider),
            BorderThickness = new Thickness(0, 0, 1, 0), Child = sideGrid, Visibility = Visibility.Collapsed,
        };

        // ---- Search card ----
        _searchBox = new TextBox { PlaceholderText = "Search this PDF", Width = 240, CornerRadius = new CornerRadius(16) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_searchBox, "Search text");
        _searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) { if (_hits.Count > 0 && _searchBox.Text == _lastQuery) StepHit(e.KeyStatus.IsMenuKeyDown ? -1 : 1); else _ = RunSearchAsync(); e.Handled = true; }
            if (e.Key == VirtualKey.Escape) ToggleSearch(false);
        };
        _searchCount = Theme.Text("", 12, color: Theme.TextSecondary);
        var prev = new ToolButton(Glyphs.MoveUp, "Previous result (Shift+Enter)", 32, 12);
        prev.Click += (_, _) => StepHit(-1);
        var next = new ToolButton(Glyphs.MoveDown, "Next result (Enter)", 32, 12);
        next.Click += (_, _) => StepHit(1);
        var closeSearch = new ToolButton(Glyphs.Close, "Close search", 32, 11);
        closeSearch.Click += (_, _) => ToggleSearch(false);
        _searchCard = new Border
        {
            Background = new SolidColorBrush(Theme.Surface), CornerRadius = new CornerRadius(20), Padding = new Thickness(10, 6, 6, 6),
            Margin = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            BorderBrush = new SolidColorBrush(Theme.Divider), BorderThickness = new Thickness(1), Shadow = new ThemeShadow(), Translation = new Vector3(0, 0, 24),
            Visibility = Visibility.Collapsed,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _searchBox, _searchCount, prev, next, closeSearch } },
        };
        _searchCount.VerticalAlignment = VerticalAlignment.Center;

        // ---- Layout ----
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Children.Add(_header);
        SetRow(_toolbar, 1);
        Children.Add(_toolbar);
        _body = new Grid();
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _body.Children.Add(_sidebar);
        var canvasArea = new Grid();
        canvasArea.Children.Add(_canvas);
        canvasArea.Children.Add(_searchCard);
        SetColumn(canvasArea, 1);
        _body.Children.Add(canvasArea);
        SetRow(_body, 2);
        Children.Add(_body);

        // Pen writes right away with the last pen, even while the toolbar is hidden (pen-first).
        SetToolbarVisible(shell.Prefs.Profile != DeviceProfileKind.Desktop && shell.Prefs.PdfToolbarVisible);
        annotate.IsSelected = _toolbarVisible;
        if (!_canvas.Controller.ActiveTool.IsInkTool() && _canvas.Controller.ActiveTool != ToolKind.TextSelect)
            _canvas.Controller.SetTool(shell.Prefs.Profile == DeviceProfileKind.Desktop ? ToolKind.TextSelect : shell.Prefs.LastPenTool);

        RegisterShortcuts();
        RestoreViewState();
        BuildThumbnails();
        // Page sizes of huge files arrive progressively; refresh the layout when they are complete.
        _ = WatchPageSizesAsync();
        OnSaveStatus();
    }

    public DocumentKind Kind => DocumentKind.Pdf;
    public string Title => _session.Title;
    public string? Path => _session.Path;
    public bool HasUnsavedChanges => _session.HasUnsavedChanges;
    internal PdfSession Session => _session;
    internal InkCanvasHost Canvas => _canvas;

    private readonly PdfAutoSaver _autosave;
    private TextBlock _saveStatus = null!;
    private bool _conflictShown;

    private void RefreshSaveState()
    {
        _saveButton.IsEnabled = _session.HasUnsavedChanges;
        _autosave?.NotifyChanged();
    }

    /// <summary>"Saved to PDF" / "Saving…" next to the title, and the choice when another device changed the file.</summary>
    private void OnSaveStatus()
    {
        _saveStatus.Text = _autosave.Status switch
        {
            PdfSaveStatus.Saved => "Saved to PDF",
            PdfSaveStatus.Pending or PdfSaveStatus.Saving => "Saving…",
            PdfSaveStatus.ReadOnly => "Read-only — changes not saved",
            PdfSaveStatus.Conflict => "Changed elsewhere — not saved",
            PdfSaveStatus.Failed => "Couldn't save — retrying",
            _ => "",
        };
        ToolTipService.SetToolTip(_saveStatus, _autosave.Detail);
        _saveButton.IsEnabled = _session.HasUnsavedChanges;
        if (_autosave.Status == PdfSaveStatus.Conflict && !_conflictShown) { _conflictShown = true; _ = ResolveConflictAsync(); }
        if (_autosave.Status == PdfSaveStatus.ReadOnly && _session.HasUnsavedChanges && !_readOnlyToastShown)
        {
            _readOnlyToastShown = true;
            Toast(_autosave.Detail ?? "This PDF is read-only. Use Save as… to keep your changes.");
        }
    }

    private bool _readOnlyToastShown;

    /// <summary>
    /// The PDF was changed outside NativeWrite while open here — typically OneDrive bringing in a
    /// version saved on another computer. Never overwrite it silently.
    /// </summary>
    private async Task ResolveConflictAsync()
    {
        var name = System.IO.Path.GetFileName(_session.Path);
        var d = new ContentDialog
        {
            Title = "This PDF changed somewhere else",
            Content = $"“{name}” was updated outside NativeWrite while you had it open — for example on another computer through OneDrive.\n\n" +
                      "Keep both: your handwriting is saved as a separate copy next to it, and you carry on in that copy.\n" +
                      "Replace: your version overwrites the other one.",
            PrimaryButtonText = "Keep both", SecondaryButtonText = "Replace", CloseButtonText = "Decide later",
            DefaultButton = ContentDialogButton.Primary, XamlRoot = XamlRoot,
        };
        ContentDialogResult r;
        try { r = await d.ShowAsync(); } catch { _conflictShown = false; return; }
        if (r == ContentDialogResult.Primary) await KeepBothAsync();
        else if (r == ContentDialogResult.Secondary) { await _autosave.OverwriteAsync(); _conflictShown = false; }
        else _conflictShown = false; // asked again on the next change
    }

    private async Task KeepBothAsync()
    {
        var src = _session.Path!;
        var dir = System.IO.Path.GetDirectoryName(src)!;
        var baseName = System.IO.Path.GetFileNameWithoutExtension(src) + $" (NativeWrite {DateTime.Now:yyyy-MM-dd HHmm})";
        var target = System.IO.Path.Combine(dir, baseName + ".pdf");
        for (int i = 2; File.Exists(target); i++) target = System.IO.Path.Combine(dir, $"{baseName} ({i}).pdf");
        try
        {
            await Task.Run(() => _session.Save(target));
            _session.AcceptDiskVersion();
            _conflictShown = false;
            _autosave.Reset();
            Toast($"Saved as {System.IO.Path.GetFileName(target)}");
        }
        catch (Exception ex)
        {
            Log.Error("Keep-both save failed", ex);
            _conflictShown = false;
            await Message("Couldn't save a copy", ex.Message + "\nTry Save as… to choose another folder.");
        }
    }

    private async Task WatchPageSizesAsync()
    {
        while (!_session.Document.PageSizesComplete && !_disposed) await Task.Delay(150);
        if (!_disposed && _session.SyncPageSizes()) _canvas.InvalidateDry();
    }

    private void SetToolbarVisible(bool on)
    {
        _toolbarVisible = on && !_reading;
        _toolbar.Visibility = _toolbarVisible ? Visibility.Visible : Visibility.Collapsed;
        _shell.Prefs.PdfToolbarVisible = on;
    }

    private void ToggleSidebar()
    {
        _sidebar.Visibility = _sidebar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (_sidebar.Visibility == Visibility.Visible) DispatcherQueue.TryEnqueue(RealizeThumbnails);
    }

    private void SetReadingMode(bool on)
    {
        _reading = on;
        _header.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        _sidebar.Visibility = Visibility.Collapsed;
        SetToolbarVisible(!on && _shell.Prefs.PdfToolbarVisible);
        _shell.SetFullScreen(on);
    }

    private void OnPageChanged(int current, int count)
    {
        _pageText.Text = $"{current + 1} / {count}";
        _zoomText.Text = $"{_canvas.Controller.Renderer.Viewport.Zoom * 100:0}%";
        // Warm the neighbours so paging feels instant.
        var pages = _session.Layer.Pages;
        foreach (var i in new[] { current + 1, current - 1, current + 2 })
            if (i >= 0 && i < pages.Count) _backgrounds.Prefetch(pages[i], _canvas.PixelsPerMm);
        SaveViewStateSoon();
    }

    // ---- Go to page / outline / thumbnails --------------------------------------------------------

    private void ShowGoToPage(FrameworkElement anchor)
    {
        var box = new NumberBox { Header = $"Page (1–{_session.Document.PageCount})", Minimum = 1, Maximum = _session.Document.PageCount, Value = _canvas.Controller.CurrentPageIndex + 1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, Width = 200 };
        var fly = new Flyout { Content = box };
        box.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) fly.Hide(); };
        fly.Closed += (_, _) => { if (!double.IsNaN(box.Value)) _canvas.Controller.GoToPage((int)box.Value - 1); };
        fly.ShowAt(anchor);
    }

    private void BuildOutline()
    {
        if (_outline.Children.Count > 0) return;
        List<OutlineItem> items;
        try { items = _session.GetOutline().ToList(); } catch { items = new(); }
        if (items.Count == 0) { _outline.Children.Add(Theme.Text("This PDF has no outline.", 13, color: Theme.TextSecondary)); return; }
        void Add(OutlineItem it, int depth)
        {
            var b = new Button
            {
                Content = Theme.Text(it.Title, 13), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(8 + depth * 14, 6, 8, 6),
            };
            int page = it.PageIndex;
            b.Click += (_, _) => { if (page >= 0) _canvas.Controller.GoToPage(page); };
            _outline.Children.Add(b);
            foreach (var c in it.Children) Add(c, depth + 1);
        }
        foreach (var it in items) Add(it, 0);
    }

    private const double ThumbWidth = 150;

    private void BuildThumbnails()
    {
        // Placeholders only; bitmaps are created for the ones scrolled into view.
        _thumbs.Children.Clear();
        var pages = _session.Layer.Pages;
        for (int i = 0; i < pages.Count; i++)
        {
            int index = i;
            var holder = new Border
            {
                Width = ThumbWidth, Height = ThumbWidth / Math.Max(0.2, pages[i].Size.AspectRatio), Background = new SolidColorBrush(Colors.White),
                BorderBrush = new SolidColorBrush(Theme.Divider), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
            };
            var label = Theme.Text($"{i + 1}", 11, color: Theme.TextSecondary);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var b = new Button { Content = new StackPanel { Spacing = 4, Children = { holder, label } }, Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Center };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, $"Page {i + 1}");
            b.Click += (_, _) => _canvas.Controller.GoToPage(index);
            _thumbs.Children.Add(b);
        }
    }

    private void RealizeThumbnails()
    {
        if (_sidebar.Visibility != Visibility.Visible) return;
        double top = _thumbScroll.VerticalOffset - 400, bottom = _thumbScroll.VerticalOffset + _thumbScroll.ViewportHeight + 400;
        double y = 12;
        var pages = _session.Layer.Pages;
        for (int i = 0; i < _thumbs.Children.Count && i < pages.Count; i++)
        {
            var b = (Button)_thumbs.Children[i];
            var holder = (Border)((StackPanel)b.Content).Children[0];
            double h = holder.Height + 30;
            bool visible = y + h >= top && y <= bottom;
            if (visible && holder.Child is null)
            {
                var page = pages[i];
                var cc = new CanvasControl { ClearColor = Colors.White };
                cc.Draw += (s, a) =>
                {
                    float k = (float)(ThumbWidth / page.Size.Width);
                    a.DrawingSession.Transform = Matrix3x2.CreateScale(k);
                    PagePainter.Paint(a.DrawingSession, s.Device, page, _session.Layer.Settings, null, k * 1.5f, backgrounds: _backgrounds);
                };
                void Refresh(Page? p) { if (p is null || p == page) cc.Invalidate(); }
                _backgrounds.Updated += Refresh;
                cc.Unloaded += (_, _) => _backgrounds.Updated -= Refresh;
                holder.Child = cc;
            }
            else if (!visible && holder.Child is not null) holder.Child = null; // release GPU surfaces far away
            y += h + _thumbs.Spacing;
        }
    }

    // ---- Search ---------------------------------------------------------------------------------

    private string _lastQuery = "";

    private void ToggleSearch(bool on)
    {
        _searchCard.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on) { _searchBox.Focus(FocusState.Programmatic); _searchBox.SelectAll(); }
        else { _searchCts?.Cancel(); _hits.Clear(); _hitIndex = -1; _searchCount.Text = ""; _canvas.InvalidateWet(); _canvas.Focus(FocusState.Programmatic); }
    }

    private async Task RunSearchAsync()
    {
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        _hits.Clear(); _hitIndex = -1;
        _lastQuery = _searchBox.Text;
        _searchCount.Text = "Searching…";
        int start = _canvas.Controller.CurrentPageIndex;
        try
        {
            await _session.SearchAsync(_lastQuery, hit => DispatcherQueue.TryEnqueue(() =>
            {
                if (cts.IsCancellationRequested) return;
                _hits.Add(hit);
                if (_hitIndex < 0) { _hitIndex = 0; ShowHit(); }
                _searchCount.Text = $"{_hitIndex + 1} of {_hits.Count}";
                _canvas.InvalidateWet();
            }), cts.Token, start);
        }
        catch (OperationCanceledException) { return; }
        if (!cts.IsCancellationRequested && _hits.Count == 0) _searchCount.Text = "No results";
    }

    private void StepHit(int delta)
    {
        if (_hits.Count == 0) return;
        _hitIndex = (_hitIndex + delta + _hits.Count) % _hits.Count;
        _searchCount.Text = $"{_hitIndex + 1} of {_hits.Count}";
        ShowHit();
    }

    private void ShowHit()
    {
        if (_hitIndex < 0 || _hitIndex >= _hits.Count) return;
        var hit = _hits[_hitIndex];
        var layout = _canvas.Controller.Renderer.Layout;
        var vp = _canvas.Controller.Renderer.Viewport;
        if (hit.PageIndex >= layout.Count) return;
        var r = hit.RectsMm[0].Offset(layout.PageRects[hit.PageIndex].X, layout.PageRects[hit.PageIndex].Y);
        var vis = vp.VisibleWorld;
        if (!vis.Contains(r.Center)) vp.Set(vp.Zoom, new Vector2(r.Center.X - vis.Width / 2, r.Center.Y - vis.Height / 3));
        vp.Clamp(layout.ContentBounds);
        _canvas.InvalidateDry();
        _canvas.InvalidateWet();
    }

    // ---- Overlays (search hits, text selection) ---------------------------------------------------

    private void DrawOverlays(CanvasDrawingSession ds, DocumentRenderer r)
    {
        var w2s = r.Viewport.WorldToScreenMatrix;
        void Fill(int page, IEnumerable<RectF> rects, Windows.UI.Color c)
        {
            if (page >= r.Layout.Count) return;
            var origin = r.Layout.PageRects[page].TopLeft;
            ds.Transform = Matrix3x2.CreateTranslation(origin) * w2s;
            foreach (var x in rects) ds.FillRectangle(x.X, x.Y, x.Width, x.Height, c);
        }
        var visible = r.Layout.VisibleRange(r.Viewport.VisibleWorld);
        for (int i = 0; i < _hits.Count; i++)
        {
            var h = _hits[i];
            if (h.PageIndex < visible.First || h.PageIndex > visible.Last) continue;
            Fill(h.PageIndex, h.RectsMm, i == _hitIndex ? Windows.UI.Color.FromArgb(150, 255, 140, 0) : Windows.UI.Color.FromArgb(90, 255, 214, 10));
        }
        if (_textSel is { } sel && sel.End != sel.Start)
        {
            int a = Math.Min(sel.Start, sel.End), b = Math.Max(sel.Start, sel.End);
            Fill(sel.Page, _session.GetTextRectsMm(sel.Page, a, b - a + 1), Windows.UI.Color.FromArgb(70, 47, 98, 240));
        }
    }

    // ---- Text selection (IExternalTool) -----------------------------------------------------------

    private IReadOnlyList<PdfCharMm> Chars(int page)
    {
        if (!_charsCache.TryGetValue(page, out var c))
        {
            c = _session.GetChars(page);
            _charsCache[page] = c;
            if (_charsCache.Count > 16) _charsCache.Remove(_charsCache.Keys.First());
        }
        return c;
    }

    private int CharAt(int page, Vector2 p)
    {
        var chars = Chars(page);
        int best = -1; float bestD = float.MaxValue;
        for (int i = 0; i < chars.Count; i++)
        {
            var b = chars[i].Box;
            if (b.IsEmpty) continue;
            float dx = MathF.Max(0, MathF.Max(b.Left - p.X, p.X - b.Right)), dy = MathF.Max(0, MathF.Max(b.Top - p.Y, p.Y - b.Bottom)) * 2;
            float d = dx + dy;
            if (d < bestD) { bestD = d; best = i; }
        }
        return bestD < 12 ? best : -1;
    }

    void IExternalTool.Begin(int pageIndex, Vector2 pageMm)
    {
        _selectionPopup.IsOpen = false;
        int c = CharAt(pageIndex, pageMm);
        _textSel = c >= 0 ? (pageIndex, c, c) : null;
        _canvas.InvalidateWet();
    }

    void IExternalTool.Continue(int pageIndex, Vector2 pageMm)
    {
        if (_textSel is not { } s || pageIndex != s.Page) return;
        int c = CharAt(pageIndex, pageMm);
        if (c >= 0) _textSel = (s.Page, s.Start, c);
        _canvas.InvalidateWet();
    }

    void IExternalTool.End(int pageIndex, Vector2 pageMm)
    {
        if (_textSel is not { } s || s.Start == s.End) { _textSel = null; _canvas.InvalidateWet(); return; }
        ShowTextMenu(s);
    }

    private void ShowTextMenu((int Page, int Start, int End) s)
    {
        int a = Math.Min(s.Start, s.End), count = Math.Abs(s.End - s.Start) + 1;
        var rects = _session.GetTextRectsMm(s.Page, a, count);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        void B(string glyph, string name, Action act) { var b = new ToolButton(glyph, name, 40, 15); b.Click += (_, _) => { act(); _selectionPopup.IsOpen = false; }; bar.Children.Add(b); }
        B(Glyphs.Copy, "Copy", () =>
        {
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetText(_session.GetText(s.Page, a, count));
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            _textSel = null;
        });
        B(Glyphs.Highlighter, "Highlight", () => Markup(s.Page, MarkupKind.Highlight, rects, ArgbColor.FromRgb(0xFFE14D)));
        B("", "Underline", () => Markup(s.Page, MarkupKind.Underline, rects, ArgbColor.FromRgb(0x2463EB)));
        B("", "Strikethrough", () => Markup(s.Page, MarkupKind.StrikeOut, rects, ArgbColor.FromRgb(0xE5383B)));
        var card = new Border { Child = bar, Background = new SolidColorBrush(Theme.Surface), CornerRadius = new CornerRadius(24), Padding = new Thickness(6, 4, 6, 4), BorderBrush = new SolidColorBrush(Theme.Divider), BorderThickness = new Thickness(1), Shadow = new ThemeShadow(), Translation = new Vector3(0, 0, 24) };
        var layout = _canvas.Controller.Renderer.Layout;
        var vp = _canvas.Controller.Renderer.Viewport;
        var first = rects.Count > 0 ? rects[0] : new RectF(0, 0, 1, 1);
        var screen = vp.WorldToScreen(first.Offset(layout.PageRects[s.Page].X, layout.PageRects[s.Page].Y));
        var origin = _canvas.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
        _selectionPopup.XamlRoot = XamlRoot;
        _selectionPopup.Child = card;
        _selectionPopup.IsLightDismissEnabled = true;
        _selectionPopup.HorizontalOffset = origin.X + screen.X;
        _selectionPopup.VerticalOffset = Math.Max(origin.Y + 4, origin.Y + screen.Y - 60);
        _selectionPopup.IsOpen = true;
    }

    private void Markup(int page, MarkupKind kind, IReadOnlyList<RectF> rects, ArgbColor color)
    {
        _session.AddTextMarkup(page, kind, rects, color);
        // One undo history: the PDF edit is undone/redone through the layer's undo stack.
        _canvas.Controller.Undo.Push(new PdfEditCommand(_session, _backgrounds, _session.Layer.Pages[page]));
        _backgrounds.Refresh(_session.Layer.Pages[page]);
        _textSel = null;
        RefreshSaveState();
        _canvas.InvalidateWet();
    }

    /// <summary>Bridges a PDFium edit (markup annotation) into the NativeWrite undo history.</summary>
    private sealed class PdfEditCommand(PdfSession session, PdfPageBackgrounds backgrounds, Page page) : IDocumentCommand
    {
        public string Name => "Mark up text";
        public void Do(NoteDocument doc) { session.Document.Undo.RedoLast(); backgrounds.Refresh(page); }
        public void Undo(NoteDocument doc) { session.Document.Undo.UndoLast(); backgrounds.Refresh(page); }
    }

    // ---- Links ----------------------------------------------------------------------------------

    private bool OnTap(int pageIndex, Vector2 pageMm)
    {
        if (!_linksCache.TryGetValue(pageIndex, out var links))
        {
            try { links = _session.GetLinks(pageIndex); } catch { links = Array.Empty<PdfLinkMm>(); }
            _linksCache[pageIndex] = links;
        }
        var link = links.FirstOrDefault(l => l.RectMm.Inflate(1).Contains(pageMm));
        if (link is null) return false;
        if (link.TargetPage >= 0) { _canvas.Controller.GoToPage(link.TargetPage); return true; }
        if (link.Uri is { } uri) _ = OpenExternalLinkAsync(uri);
        return true;
    }

    /// <summary>External links never open automatically: the user confirms first.</summary>
    private async Task OpenExternalLinkAsync(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https" or "mailto")) return;
        var d = new ContentDialog { Title = "Open link?", Content = u.ToString(), PrimaryButtonText = "Open", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary, XamlRoot = XamlRoot };
        if (await d.ShowAsync() == ContentDialogResult.Primary) await Launcher.LaunchUriAsync(u);
    }

    // ---- Saving, export, printing -------------------------------------------------------------------

    public async Task<bool> SaveAsync(bool saveAs = false)
    {
        string? path = saveAs || _session.Path is null || IsReadOnly(_session.Path) ? await Pickers.PickSaveAsync(_shell.Hwnd, _session.Title, "PDF document", ".pdf") : _session.Path;
        if (path is null) return false;
        try
        {
            var snap = _session.CaptureForSave();
            if (snap is null) { await Task.Delay(300); snap = _session.CaptureForSave(); }
            if (snap is null) throw new PdfSaveRetryException();
            await Task.Run(() => _session.Save(snap, path));
            _autosave.Reset();
            RefreshSaveState();
            if (_autosave.Status != PdfSaveStatus.Saved || saveAs) Toast("Saved");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("PDF save failed", ex);
            await Message("Couldn't save the PDF", ex.Message + (saveAs ? "" : "\nTry Save as… to save a copy elsewhere."));
            return false;
        }
    }

    private static bool IsReadOnly(string path)
    {
        try { return new FileInfo(path).IsReadOnly; } catch { return true; }
    }

    private void ShowMore(FrameworkElement anchor)
    {
        var m = new MenuFlyout();
        Menus.Add(m, "Save as…", Glyphs.Save, async () => await SaveAsync(saveAs: true));
        Menus.Add(m, "Save an annotated copy…", Glyphs.Copy, async () =>
        {
            var p = await Pickers.PickSaveAsync(_shell.Hwnd, _session.Title + " (annotated)", "PDF document", ".pdf");
            if (p is null) return;
            var snap = _session.CaptureForSave();
            if (snap is null) { await Task.Delay(300); snap = _session.CaptureForSave(); }
            if (snap is null) { Toast("Still loading ink — try again in a moment."); return; }
            await Task.Run(() => _session.Save(snap, p, becomeDocumentPath: false));
            Toast("Annotated copy saved");
        });
        Menus.Add(m, "Export flattened PDF…", Glyphs.Pdf, async () =>
        {
            var p = await Pickers.PickSaveAsync(_shell.Hwnd, _session.Title + " (flattened)", "PDF document", ".pdf");
            if (p is not null) { await Task.Run(() => _session.ExportFlattened(p)); Toast("Flattened PDF exported"); }
        });
        Menus.Add(m, "Export this page as PNG…", Glyphs.Image, async () => await ExportPagePngAsync(_canvas.Controller.CurrentPageIndex));
        Menus.Add(m, "Save as NativeWrite notebook", Glyphs.Notes, async () => await SaveAsNotebookAsync());
        m.Items.Add(new MenuFlyoutSeparator());
        Menus.Add(m, "Print… (with annotations)", "", async () => await PrintAsync(true));
        Menus.Add(m, "Print… (without annotations)", "", async () => await PrintAsync(false));
        m.Items.Add(new MenuFlyoutSeparator());
        var scroll = new MenuFlyoutSubItem { Text = "Scrolling", Icon = new FontIcon { Glyph = Glyphs.Pages, FontFamily = Theme.Icons } };
        foreach (var (label, dir) in new[] { ("Continuous vertical", ScrollDirection.Vertical), ("Horizontal", ScrollDirection.Horizontal), ("Two-page spreads", ScrollDirection.TwoPageHorizontal) })
        {
            var item = new ToggleMenuFlyoutItem { Text = label, IsChecked = _session.Layer.Settings.Scroll == dir };
            item.Click += (_, _) => SetScroll(dir);
            scroll.Items.Add(item);
        }
        m.Items.Add(scroll);
        Menus.Add(m, "Rotate page clockwise", "", RotateCurrentPage);
        Menus.Add(m, "Reading mode (F11)", Glyphs.FullScreen, () => SetReadingMode(true));
        m.Items.Add(new MenuFlyoutSeparator());
        Menus.Add(m, "Make NativeWrite my default PDF viewer", "", () => _ = Platform.FileAssociations.OpenDefaultAppsSettingsAsync());
        Menus.Add(m, "Show in File Explorer", Glyphs.Folder, () => { if (_session.Path is { } p) Platform.ShellIntegration.RevealInExplorer(p); });
        m.ShowAt(anchor);
    }

    private void SetScroll(ScrollDirection dir)
    {
        // A view preference: applied without touching the PDF or the undo history.
        new ChangeSettingsCommand(_session.Layer, _session.Layer.Settings with { Scroll = dir }).Do(_session.Layer);
        _canvas.Controller.FitWidth();
    }

    private void RotateCurrentPage()
    {
        int i = _canvas.Controller.CurrentPageIndex;
        var page = _session.Layer.Pages[i];
        var old = page.Size;
        _session.Document.RotatePages(new[] { i }, 1);
        // Ink turns with the page: (x, y) → (H - y, x) for a clockwise quarter turn.
        var m = Matrix3x2.CreateRotation(MathF.PI / 2) * Matrix3x2.CreateTranslation(old.Height, 0);
        var rotated = page.Strokes.Select(s => s.Transformed(m)).ToList();
        var cmds = new List<IDocumentCommand> { new ResizePageCommand(page, old.Rotated) };
        if (rotated.Count > 0) cmds.Add(new ReplaceContentCommand("Rotate ink", page, page.Strokes.ToList(), rotated, insertAtRemovedPosition: true));
        var composite = new CompositeCommand("Rotate page", cmds);
        composite.Do(_session.Layer);
        _canvas.Controller.Undo.Push(new RotateCommand(composite, _session, _backgrounds, page));
        _backgrounds.Refresh(page);
        RefreshSaveState();
    }

    private sealed class RotateCommand(IDocumentCommand layer, PdfSession session, PdfPageBackgrounds backgrounds, Page page) : IDocumentCommand
    {
        public string Name => "Rotate page";
        public void Do(NoteDocument doc) { session.Document.Undo.RedoLast(); layer.Do(doc); backgrounds.Refresh(page); }
        public void Undo(NoteDocument doc) { session.Document.Undo.UndoLast(); layer.Undo(doc); backgrounds.Refresh(page); }
    }

    private async Task PrintAsync(bool annotations)
    {
        try { await PdfPrinting.PrintAsync(_shell.Hwnd, _session, annotations); }
        catch (Exception ex) { Log.Error("Print failed", ex); await Message("Printing failed", ex.Message); }
    }

    private async Task ExportPagePngAsync(int index)
    {
        var device = _canvas.Device;
        if (device is null) return;
        var path = await Pickers.PickSaveAsync(_shell.Hwnd, $"{_session.Title} - page {index + 1}", "PNG image", ".png");
        if (path is null) return;
        var page = _session.Layer.Pages[index];
        float pxPerMm = 200f / 25.4f;
        using var px = await Task.Run(() => _session.Document.RenderPage(index, 200.0 / 72.0, NativeWrite.Pdf.Documents.RenderOptions.Export));
        if (px is null) return;
        var bytes = px.Span.ToArray();
        using var bg = CanvasBitmap.CreateFromBytes(device, bytes, px.Width, px.Height, Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, 96);
        using var rt = new CanvasRenderTarget(device, px.Width, px.Height, 96);
        using (var ds = rt.CreateDrawingSession())
        {
            ds.DrawImage(bg);
            ds.Transform = Matrix3x2.CreateScale(pxPerMm);
            PagePainter.Paint(ds, device, page, _session.Layer.Settings, null, pxPerMm, inkOnly: true);
        }
        using var ms = new MemoryStream();
        await rt.SaveAsync(ms.AsRandomAccessStream(), CanvasBitmapFileFormat.Png);
        await File.WriteAllBytesAsync(path, ms.ToArray());
        Toast($"Exported {System.IO.Path.GetFileName(path)}");
    }

    private async Task SaveAsNotebookAsync()
    {
        try
        {
            var lib = _shell.Library;
            var folder = System.IO.Path.Combine(lib.Root, "PDF notebooks");
            Directory.CreateDirectory(folder);
            string notePath = await Task.Run(() => PdfToNotebook.Create(_session, lib, folder));
            Toast($"Saved to your library as “{System.IO.Path.GetFileNameWithoutExtension(notePath)}”");
        }
        catch (Exception ex) { Log.Error("Save as notebook failed", ex); await Message("Couldn't create the notebook", ex.Message); }
    }

    // ---- Keyboard ----------------------------------------------------------------------------------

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
            KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden; // no "Ctrl+Z" tooltips over the page
        }
        var ctrl = VirtualKeyModifiers.Control;
        var c = _canvas.Controller;
        K(VirtualKey.F, ctrl, () => ToggleSearch(true));
        K(VirtualKey.S, ctrl, () => _ = SaveAsync());
        K(VirtualKey.S, ctrl | VirtualKeyModifiers.Shift, () => _ = SaveAsync(saveAs: true));
        K(VirtualKey.P, ctrl, () => _ = PrintAsync(true));
        K(VirtualKey.Z, ctrl, c.PerformUndo);
        K(VirtualKey.Y, ctrl, c.PerformRedo);
        K(VirtualKey.PageDown, VirtualKeyModifiers.None, () => c.GoToPage(c.CurrentPageIndex + 1));
        K(VirtualKey.PageUp, VirtualKeyModifiers.None, () => c.GoToPage(c.CurrentPageIndex - 1));
        K(VirtualKey.Home, VirtualKeyModifiers.None, () => c.GoToPage(0));
        K(VirtualKey.End, VirtualKeyModifiers.None, () => c.GoToPage(int.MaxValue));
        K(VirtualKey.Right, VirtualKeyModifiers.None, () => { if (_session.Layer.Settings.Scroll != ScrollDirection.Vertical) c.GoToPage(c.CurrentPageIndex + 1); });
        K(VirtualKey.Left, VirtualKeyModifiers.None, () => { if (_session.Layer.Settings.Scroll != ScrollDirection.Vertical) c.GoToPage(c.CurrentPageIndex - 1); });
        K((VirtualKey)187, ctrl, () => c.ZoomBy(1.25f));
        K((VirtualKey)189, ctrl, () => c.ZoomBy(0.8f));
        K(VirtualKey.Number0, ctrl, () => c.FitWidth());
        K(VirtualKey.Number1, ctrl, () => c.FitPage());
        K(VirtualKey.T, VirtualKeyModifiers.None, () => c.SetTool(ToolKind.TextSelect));
        K(VirtualKey.P, VirtualKeyModifiers.None, () => c.SetTool(_shell.Prefs.LastPenTool));
        K(VirtualKey.H, VirtualKeyModifiers.None, () => c.SetTool(ToolKind.Highlighter));
        K(VirtualKey.E, VirtualKeyModifiers.None, () => c.SetTool(_shell.Prefs.LastEraser));
        K(VirtualKey.F11, VirtualKeyModifiers.None, () => SetReadingMode(!_reading));
        K(VirtualKey.Escape, VirtualKeyModifiers.None, () =>
        {
            if (_reading) SetReadingMode(false);
            else if (_searchCard.Visibility == Visibility.Visible) ToggleSearch(false);
            else { _textSel = null; c.ClearSelection(); _canvas.InvalidateWet(); }
        });
    }

    // ---- View state memory ---------------------------------------------------------------------------

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _viewTimer;

    private void SaveViewStateSoon()
    {
        _viewTimer ??= CreateViewTimer();
        _viewTimer.Stop();
        _viewTimer.Start();
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer CreateViewTimer()
    {
        var t = DispatcherQueue.CreateTimer();
        t.Interval = TimeSpan.FromSeconds(1.5);
        t.IsRepeating = false;
        t.Tick += (_, _) =>
        {
            if (_session.Path is not { } path) return;
            var v = _canvas.Controller.Renderer.Viewport;
            _shell.Prefs.RememberView(path, new ViewState(_canvas.Controller.CurrentPageIndex, v.Zoom, v.Offset.X, v.Offset.Y));
            _shell.SavePreferences();
        };
        return t;
    }

    private void RestoreViewState()
    {
        if (_session.Path is { } p && _shell.Prefs.RecallView(p) is { } v) _session.Layer.View = v;
    }

    // ---- Lifecycle -----------------------------------------------------------------------------------

    private bool _disposed;

    public async Task<bool> ConfirmCloseAsync()
    {
        if (!_session.HasUnsavedChanges) return true;
        // Autosave on: finish writing the last strokes into the PDF and close without asking.
        if (_autosave.Enabled && _autosave.Status is not (PdfSaveStatus.ReadOnly or PdfSaveStatus.Conflict))
        {
            for (int i = 0; i < 10 && _session.HasUnsavedChanges; i++)
            {
                if (await _autosave.SaveNowAsync()) return true;
                if (_autosave.Status is PdfSaveStatus.ReadOnly or PdfSaveStatus.Conflict or PdfSaveStatus.Failed) break;
                await Task.Delay(200);
            }
            if (!_session.HasUnsavedChanges) return true;
        }
        var d = new ContentDialog
        {
            Title = "Save changes to this PDF?", Content = "Your handwriting and highlights are saved into the PDF as standard annotations.",
            PrimaryButtonText = "Save", SecondaryButtonText = "Don't save", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary, XamlRoot = XamlRoot,
        };
        var r = await d.ShowAsync();
        if (r == ContentDialogResult.Primary) return await SaveAsync();
        return r == ContentDialogResult.Secondary;
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        _searchCts?.Cancel();
        _selectionPopup.IsOpen = false;
        _tools.ClosePanels();
        _autosave.Dispose();
        _backgrounds.Dispose();
        _session.Dispose();
        return ValueTask.CompletedTask;
    }

    private void Toast(string message)
    {
        var bar = new InfoBar { Message = message, IsOpen = true, Severity = InfoBarSeverity.Success, IsClosable = true, Margin = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
        SetRow(bar, 2);
        Children.Add(bar);
        var t = DispatcherQueue.CreateTimer();
        t.Interval = TimeSpan.FromSeconds(3);
        t.IsRepeating = false;
        t.Tick += (_, _) => Children.Remove(bar);
        t.Start();
    }

    private async Task Message(string title, string text)
    {
        var d = new ContentDialog { Title = title, Content = text, CloseButtonText = "OK", XamlRoot = XamlRoot };
        try { await d.ShowAsync(); } catch { }
    }
}
