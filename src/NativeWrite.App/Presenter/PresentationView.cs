using System.Numerics;
using System.Text.Json.Nodes;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using NativeWrite.App.Controls;
using NativeWrite.App.Services;
using NativeWrite.App.Shell;
using NativeWrite.Core.Document;
using NativeWrite.Core.Profiles;
using NativeWrite.Present.Annotations;
using NativeWrite.Present.Engine;
using NativeWrite.Present.Providers;
using Windows.System;

using Page = NativeWrite.Core.Document.Page;
using RectF = NativeWrite.Core.Geometry.RectF;

namespace NativeWrite.App.Presenter;

/// <summary>
/// NativeWrite Presenter — edit mode. A compact white toolbar whose middle section changes with
/// the selection (text formatting for text, fill/outline/arrange for shapes), a collapsible slide
/// sidebar, the slide canvas, collapsible animation/transition/design panels and speaker notes.
/// Everything is a DeckCraft command, so it is undoable and saves to PPTX.
/// </summary>
public sealed class PresentationView : Grid, IDocumentView
{
    private readonly IShell _shell;
    private readonly DeckEngine _engine;
    private readonly SlideCanvas _canvas;
    private readonly StackPanel _thumbs = new() { Spacing = 8 };
    private readonly Border _sidebar;
    private readonly Border _rightPanel;
    private readonly ContentPresenter _rightContent = new();
    private readonly Border _notesPane;
    private readonly TextBox _notes;
    private readonly StackPanel _contextTools = new() { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title;
    private readonly ToolButton _undo, _redo, _save;
    private readonly Dictionary<ulong, BitmapImage> _thumbCache = new();
    private readonly DeviceProfile _profile;
    private string _contextMode = "";
    private string _rightTab = "";
    private int _thumbGen;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _thumbTimer;
    internal SlideAnnotations? Annotations { get; private set; }

    private PresentationView(IShell shell, DeckEngine engine)
    {
        _shell = shell;
        _engine = engine;
        _profile = DeviceProfile.For(shell.Prefs.Profile);
        Background = new SolidColorBrush(Theme.Workspace);
        _canvas = new SlideCanvas(engine);
        _canvas.StateChanged += OnStateChanged;
        _canvas.ContextRequested += ShowCanvasMenu;

        _thumbTimer = DispatcherQueue.CreateTimer();
        _thumbTimer.Interval = TimeSpan.FromMilliseconds(350);
        _thumbTimer.IsRepeating = false;
        _thumbTimer.Tick += (_, _) => _ = RefreshThumbnailsAsync();

        double hb = _profile.HeaderHeight - 8, tb = _profile.ToolbarButtonSize, ti = _profile.ToolbarIconSize;

        // ---- Header ----
        var header = new Grid { Height = _profile.HeaderHeight, Background = new SolidColorBrush(Theme.Surface), Padding = new Thickness(4, 0, 0, 0) };
        foreach (var w in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(shell.CaptionButtonsWidth) })
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var back = new ToolButton(Glyphs.Back, "Back", hb, 16);
        back.Click += async (_, _) => await _shell.ShowLibraryAsync();
        header.Children.Add(back);
        _title = Theme.Text("", 16);
        _title.Margin = new Thickness(8, 0, 12, 0);
        _title.MaxWidth = 380;
        SetColumn(_title, 1);
        header.Children.Add(_title);
        var drag = new Border { Background = new SolidColorBrush(Colors.Transparent) };
        SetColumn(drag, 2);
        header.Children.Add(drag);
        Loaded += (_, _) => { _shell.SetTitleBarDragRegion(drag); _canvas.Focus(FocusState.Programmatic); };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        _undo = new ToolButton(Glyphs.Undo, "Undo (Ctrl+Z)", hb, 15);
        _undo.Click += (_, _) => Run("edit.undo");
        _redo = new ToolButton(Glyphs.Redo, "Redo (Ctrl+Y)", hb, 15);
        _redo.Click += (_, _) => Run("edit.redo");
        _save = new ToolButton(Glyphs.Save, "Save (Ctrl+S)", hb, 15);
        _save.Click += async (_, _) => await SaveAsync();
        var present = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Theme.Glyph("", 14, Colors.White), Theme.Text("Present", 14, bold: true, color: Colors.White) } },
            Background = new SolidColorBrush(Theme.Accent), CornerRadius = new CornerRadius(18), Padding = new Thickness(16, 6, 16, 6),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(present, "Present (F5)");
        ToolTipService.SetToolTip(present, "Present from the current slide (F5: from the beginning)");
        present.Click += (_, _) => _ = PresentAsync(_canvas.State.Slide);
        var presentMore = new ToolButton("", "Presentation options", hb, 12);
        presentMore.Click += (_, _) => ShowPresentMenu(presentMore);
        var more = new ToolButton(Glyphs.More, "More", hb, 15);
        more.Click += (_, _) => ShowMoreMenu(more);
        foreach (var e in new UIElement[] { _undo, _redo, _save, present, presentMore, more }) actions.Children.Add(e);
        SetColumn(actions, 3);
        header.Children.Add(actions);

        // ---- Toolbar: insert tools | contextual formatting | panels ----
        var toolbar = new Grid { Height = _profile.ToolbarHeight, Background = new SolidColorBrush(Theme.Surface), BorderBrush = new SolidColorBrush(Theme.Divider), BorderThickness = new Thickness(0, 0, 0, 1) };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        ToolButton T(string glyph, string name, Action<FrameworkElement> act) { var b = new ToolButton(glyph, name, tb, ti); b.Click += (_, _) => act(b); row.Children.Add(b); return b; }
        var sidebarToggle = T("", "Slides", _ => ToggleSidebar());
        Sep(row);
        T("", "Select (Esc)", _ => { _engine.SetTool("select"); });
        T("", "Text box", _ => { _engine.SetTool("textBox"); });
        T("", "Shapes", ShowShapeGallery);
        T(Glyphs.Picture, "Picture", async _ => await InsertPictureAsync());
        T("", "Table", ShowTablePicker);
        T("", "Video or audio", async _ => await InsertMediaAsync());
        T(Glyphs.Camera, "Screenshot", _ => _shell.LaunchCapture(null));
        Sep(row);
        row.Children.Add(_contextTools);
        Sep(row);
        T("", "Animations", _ => ToggleRight("animations"));
        T("", "Transitions", _ => ToggleRight("transitions"));
        T(Glyphs.Style, "Design", _ => ToggleRight("design"));
        T("", "Speaker notes", _ => _notesPane!.Visibility = _notesPane.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible);
        toolbar.Children.Add(new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Auto, VerticalScrollMode = ScrollMode.Disabled });

        // ---- Sidebar ----
        var newSlide = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Theme.Glyph(Glyphs.Add, 13), Theme.Text("New slide", 13) } }, HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(12), Margin = new Thickness(10, 6, 10, 10) };
        newSlide.Click += (_, _) => ShowLayoutMenu(newSlide, at: _canvas.State.Slide + 1);
        var sideGrid = new Grid();
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sideGrid.Children.Add(new ScrollViewer { Content = _thumbs, Padding = new Thickness(10), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        SetRow(newSlide, 1); sideGrid.Children.Add(newSlide);
        _sidebar = new Border { Width = 210, Background = new SolidColorBrush(Theme.Surface), BorderBrush = new SolidColorBrush(Theme.Divider), BorderThickness = new Thickness(0, 0, 1, 0), Child = sideGrid };

        // ---- Right panel & notes ----
        _rightPanel = new Border { Width = 300, Background = new SolidColorBrush(Theme.Surface), BorderBrush = new SolidColorBrush(Theme.Divider), BorderThickness = new Thickness(1, 0, 0, 0), Padding = new Thickness(14), Child = new ScrollViewer { Content = _rightContent }, Visibility = Visibility.Collapsed };
        _notes = new TextBox { PlaceholderText = "Speaker notes", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Height = 110 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_notes, "Speaker notes");
        _notes.LostFocus += (_, _) => SaveNotes();
        _notesPane = new Border { Background = new SolidColorBrush(Theme.Surface), BorderBrush = new SolidColorBrush(Theme.Divider), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 6, 12, 6), Child = _notes, Visibility = Visibility.Collapsed };

        // ---- Layout ----
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Children.Add(header);
        SetRow(toolbar, 1); Children.Add(toolbar);
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.Children.Add(_sidebar);
        SetColumn(_canvas, 1); body.Children.Add(_canvas);
        SetColumn(_rightPanel, 2); body.Children.Add(_rightPanel);
        SetRow(body, 2); Children.Add(body);
        SetRow(_notesPane, 3); Children.Add(_notesPane);

        RegisterShortcuts();
        _canvas.Refresh();
    }

    // ---- Opening ---------------------------------------------------------------------------------

    private static async Task OpenWithImpressAsync(IShell shell, string path)
    {
        var impress = ProviderDetection.DetectAll().FirstOrDefault(p => p.Available && p.Kind is ProviderKind.LibreOffice or ProviderKind.OpenOffice);
        if (impress?.Path is null)
        {
            await DependencyGuide.ShowAsync(shell, path, new[] { "NativeWrite's built-in engine can't read OpenDocument (.odp) presentations yet. LibreOffice or OpenOffice can open them, or save the deck as .pptx." });
            return;
        }
        var d = new ContentDialog
        {
            Title = "Open in " + impress.Name + "?",
            Content = "NativeWrite can't edit OpenDocument (.odp) presentations yet. " + impress.Name + " can open or present it; saving it as .pptx lets NativeWrite edit and annotate it.",
            PrimaryButtonText = "Present", SecondaryButtonText = "Open", CloseButtonText = "Cancel", XamlRoot = shell.XamlRoot,
        };
        var r = await d.ShowAsync();
        if (r == ContentDialogResult.None) return;
        var psi = new System.Diagnostics.ProcessStartInfo(impress.Path) { UseShellExecute = false };
        if (r == ContentDialogResult.Primary) psi.ArgumentList.Add(impress.Kind == ProviderKind.OpenOffice ? "-show" : "--show");
        psi.ArgumentList.Add(path);
        try { System.Diagnostics.Process.Start(psi); }
        catch (Exception ex) { Log.Error("Starting Impress failed", ex); }
    }

    /// <summary>Opens (or creates, when <paramref name="path"/> is null) a presentation in the integrated engine.</summary>
    public static async Task<PresentationView?> OpenAsync(IShell shell, string? path, string? template = null)
    {
        // The integrated engine reads PowerPoint formats only; OpenDocument decks go to Impress.
        if (path is not null && System.IO.Path.GetExtension(path).Equals(".odp", StringComparison.OrdinalIgnoreCase))
        {
            await OpenWithImpressAsync(shell, path);
            return null;
        }
        if (!DeckEngine.Available)
        {
            // No integrated engine: offer the installed apps instead.
            await DependencyGuide.ShowAsync(shell, path);
            return null;
        }
        var engine = await Task.Run(() =>
        {
            var e = new DeckEngine();
            if (path is null)
            {
                if (template is not null) e.Execute("file.new", new { template }); else e.New();
            }
            else e.Open(path);
            return e;
        });
        var view = new PresentationView(shell, engine);
        var st = engine.State;
        if (st.MissingFonts.Count > 0)
            view.Toast($"Some fonts aren't installed and were substituted: {string.Join(", ", st.MissingFonts.Take(4))}");
        if (path is not null && System.IO.Path.GetExtension(path).ToLowerInvariant() is ".ppt" or ".pps" or ".pot")
            view.Toast("This older PowerPoint file opens for editing; saving creates a new .pptx so the original is kept.");
        return view;
    }

    public DocumentKind Kind => DocumentKind.Presentation;
    public string Title => _canvas.State.Title;
    public string? Path => _canvas.State.Path;
    public bool HasUnsavedChanges => _canvas.State.Dirty;
    internal DeckEngine Engine => _engine;
    internal SlideCanvas Canvas => _canvas;

    // ---- State updates ---------------------------------------------------------------------------

    private void OnStateChanged()
    {
        var st = _canvas.State;
        _title.Text = (st.Dirty ? "● " : "") + st.Title;
        _undo.IsEnabled = st.CanUndo;
        _redo.IsEnabled = st.CanRedo;
        _save.IsEnabled = st.Dirty;
        UpdateContextTools(st);
        _thumbTimer.Stop();
        _thumbTimer.Start();
        if (_lastNotesSlide != st.Slide && FocusManager.GetFocusedElement(XamlRoot) != _notes) LoadNotes();
        if (Annotations is not null) Annotations.Sync(st.SlideIds, st.SlideWidth, st.SlideHeight);
        if (_rightTab == "animations") BuildAnimationsPanel();
    }

    /// <summary>Runs a command and refreshes; engine refusals are shown as a short message.</summary>
    internal JsonNode? Run(string id, object? args = null)
    {
        var r = _engine.TryExecute(id, args, out var error);
        if (error is not null) Toast(error);
        _canvas.Refresh();
        return r;
    }

    private static void Sep(Panel row) => row.Children.Add(new Border { Width = 1, Height = 24, Margin = new Thickness(6, 0, 6, 0), Background = new SolidColorBrush(Theme.Divider), VerticalAlignment = VerticalAlignment.Center });

    // ---- Contextual formatting -------------------------------------------------------------------

    private static readonly string[] Palette = { "#1A1A1A", "#FFFFFF", "#E5383B", "#F77F00", "#FCBF49", "#2A9D4B", "#2EC4B6", "#2463EB", "#1B2A6B", "#8E44AD", "#E76F9C", "#6B7280" };

    private void UpdateContextTools(DeckState st)
    {
        string mode = st.EditingText is not null ? "text" : st.Selection.Count > 0 ? "shape" : "slide";
        if (mode == _contextMode) return;
        _contextMode = mode;
        _contextTools.Children.Clear();
        double b = _profile.ToolbarButtonSize, i = _profile.ToolbarIconSize;
        void T(string glyph, string name, Action<FrameworkElement> act) { var t = new ToolButton(glyph, name, b, i); t.Click += (_, _) => act(t); _contextTools.Children.Add(t); }
        if (mode == "text")
        {
            var fonts = new ComboBox { Width = 150, IsEditable = true, PlaceholderText = "Font", VerticalAlignment = VerticalAlignment.Center };
            foreach (var f in SystemFonts.Value) fonts.Items.Add(f);
            fonts.SelectionChanged += (_, _) => { if (fonts.SelectedItem is string f) Run("format.font", new { family = f }); };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(fonts, "Font");
            _contextTools.Children.Add(fonts);
            var size = new ComboBox { Width = 76, IsEditable = true, PlaceholderText = "Size", VerticalAlignment = VerticalAlignment.Center };
            foreach (var s in new[] { 10, 12, 14, 18, 20, 24, 28, 32, 36, 44, 54, 66, 80, 96 }) size.Items.Add(s.ToString());
            size.TextSubmitted += (_, e) => { if (double.TryParse(e.Text, out var pt)) Run("format.size", new { size = pt }); };
            size.SelectionChanged += (_, _) => { if (size.SelectedItem is string s && double.TryParse(s, out var pt)) Run("format.size", new { size = pt }); };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(size, "Font size");
            _contextTools.Children.Add(size);
            T("", "Bold (Ctrl+B)", _ => Run("format.bold"));
            T("", "Italic (Ctrl+I)", _ => Run("format.italic"));
            T("", "Underline (Ctrl+U)", _ => Run("format.underline"));
            T("", "Strikethrough", _ => Run("format.strikethrough"));
            T("", "Text colour", a => PickColor(a, c => Run("format.color", new { color = c })));
            T(Glyphs.Highlighter, "Highlight", a => PickColor(a, c => Run("format.highlight", new { color = c }), allowNone: true, noneAction: () => Run("format.highlight")));
            T("", "Align left", _ => Run("format.align", new { align = "left" }));
            T("", "Centre", _ => Run("format.align", new { align = "center" }));
            T("", "Align right", _ => Run("format.align", new { align = "right" }));
            T("", "Bullets", _ => Run("format.bullets"));
            T("", "Numbering", _ => Run("format.numbering"));
            T("", "Line spacing", a =>
            {
                var m = new MenuFlyout();
                foreach (var l in new[] { 1.0, 1.15, 1.5, 2.0 }) Menus.Add(m, $"{l:0.##}", "", () => Run("format.lineSpacing", new { lines = l }));
                m.ShowAt(a);
            });
            T("", "Vertical alignment", a =>
            {
                var m = new MenuFlyout();
                foreach (var (label, v) in new[] { ("Top", "top"), ("Middle", "middle"), ("Bottom", "bottom") }) Menus.Add(m, label, "", () => Run("format.anchor", new { anchor = v }));
                m.ShowAt(a);
            });
        }
        else if (mode == "shape")
        {
            T("", "Fill", a => PickColor(a, c => Run("shape.fill", new { color = c }), allowNone: true, noneAction: () => Run("shape.fill", new { none = true })));
            T("", "Outline", a => PickColor(a, c => Run("shape.line", new { color = c }), allowNone: true, noneAction: () => Run("shape.line", new { none = true })));
            T("", "Outline width", a =>
            {
                var m = new MenuFlyout();
                foreach (var w in new[] { 0.75, 1.5, 2.25, 3, 4.5, 6 }) Menus.Add(m, $"{w} pt", "", () => Run("shape.line", new { width = w }));
                m.ShowAt(a);
            });
            T("", "Edit text", _ => Run("text.edit"));
            T("", "Bring to front", _ => Run("arrange.bringToFront"));
            T("", "Send to back", _ => Run("arrange.sendToBack"));
            T("", "Align", a =>
            {
                var m = new MenuFlyout();
                foreach (var (label, edge) in new[] { ("Left", "left"), ("Centre", "center"), ("Right", "right"), ("Top", "top"), ("Middle", "middle"), ("Bottom", "bottom") })
                    Menus.Add(m, $"Align {label.ToLowerInvariant()}", "", () => Run("arrange.align", new { edge }));
                m.Items.Add(new MenuFlyoutSeparator());
                Menus.Add(m, "Distribute horizontally", "", () => Run("arrange.distribute", new { axis = "horizontal" }));
                Menus.Add(m, "Distribute vertically", "", () => Run("arrange.distribute", new { axis = "vertical" }));
                m.ShowAt(a);
            });
            T("", "Group", _ => Run("arrange.group"));
            T("", "Ungroup", _ => Run("arrange.ungroup"));
            T("", "Rotate right", _ => Run("arrange.rotateRight"));
            T(Glyphs.Lock, "Lock / unlock", _ => Run("shape.lock"));
            T(Glyphs.Duplicate, "Duplicate (Ctrl+D)", _ => Run("edit.duplicate"));
            T(Glyphs.Delete, "Delete", _ => Run("edit.delete"));
        }
        else
        {
            T(Glyphs.Add, "New slide", a => ShowLayoutMenu(a, _canvas.State.Slide + 1));
            T("", "Layout", a => ShowLayoutMenu(a, null));
            T("", "Background", a => PickColor(a, c => Run("design.background", new { color = c })));
        }
    }

    private static readonly Lazy<List<string>> SystemFonts = new(() =>
    {
        try { return CanvasTextFormat.GetSystemFontFamilies().Distinct().OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToList(); }
        catch { return new List<string> { "Segoe UI", "Calibri", "Arial", "Times New Roman" }; }
    });

    private void PickColor(FrameworkElement anchor, Action<string> apply, bool allowNone = false, Action? noneAction = null)
    {
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 38, ItemHeight = 38, MaximumRowsOrColumns = 6 };
        var fly = new Flyout();
        foreach (var hex in Palette)
        {
            var sw = new ColorSwatch(NativeWrite.Core.Ink.ArgbColor.Parse(hex).ToColor(), hex, 36);
            sw.Click += (_, _) => { apply(hex); fly.Hide(); };
            grid.Children.Add(sw);
        }
        var panel = new StackPanel { Spacing = 8, Children = { grid } };
        if (allowNone)
        {
            var none = new Button { Content = "None", HorizontalAlignment = HorizontalAlignment.Stretch };
            none.Click += (_, _) => { noneAction?.Invoke(); fly.Hide(); };
            panel.Children.Add(none);
        }
        var custom = new Button { Content = "More colours…", HorizontalAlignment = HorizontalAlignment.Stretch };
        custom.Click += (_, _) =>
        {
            var picker = new ColorPicker { IsAlphaEnabled = false };
            var f2 = new Flyout { Content = picker };
            f2.Closed += (_, _) => apply($"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}");
            fly.Hide();
            f2.ShowAt(anchor);
        };
        panel.Children.Add(custom);
        fly.Content = panel;
        fly.ShowAt(anchor);
    }

    // ---- Insert ---------------------------------------------------------------------------------

    private void ShowShapeGallery(FrameworkElement anchor)
    {
        var presets = new (string Name, string Label, string Glyph)[]
        {
            ("rect", "Rectangle", ""), ("roundRect", "Rounded rectangle", ""), ("ellipse", "Oval", ""), ("triangle", "Triangle", ""),
            ("line", "Line", ""), ("straightConnector1", "Arrow", ""), ("rightArrow", "Block arrow", ""), ("star5", "Star", ""),
            ("wedgeRectCallout", "Callout", ""), ("wedgeEllipseCallout", "Speech bubble", ""), ("cloudCallout", "Thought bubble", ""), ("heart", "Heart", ""),
            ("hexagon", "Hexagon", ""), ("chevron", "Chevron", ""), ("plus", "Plus", ""), ("donut", "Ring", ""),
        };
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 48, ItemHeight = 48, MaximumRowsOrColumns = 4 };
        var fly = new Flyout();
        foreach (var (name, label, glyph) in presets)
        {
            var b = new ToolButton(glyph, label, 44, 18);
            b.Click += (_, _) => { _engine.SetTool(name); fly.Hide(); Toast($"Drag on the slide to draw: {label}"); };
            grid.Children.Add(b);
        }
        fly.Content = grid;
        fly.ShowAt(anchor);
    }

    private void ShowTablePicker(FrameworkElement anchor)
    {
        var rows = new NumberBox { Header = "Rows", Value = 3, Minimum = 1, Maximum = 30, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var cols = new NumberBox { Header = "Columns", Value = 3, Minimum = 1, Maximum = 20, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var ok = new Button { Content = "Insert table", HorizontalAlignment = HorizontalAlignment.Stretch };
        var fly = new Flyout { Content = new StackPanel { Spacing = 10, Width = 200, Children = { rows, cols, ok } } };
        ok.Click += (_, _) => { Run("insert.table", new { rows = (int)rows.Value, cols = (int)cols.Value }); fly.Hide(); };
        fly.ShowAt(anchor);
    }

    private async Task InsertPictureAsync()
    {
        var file = await Pickers.PickImageAsync(_shell.Hwnd);
        if (file is not null) Run("insert.picture", new { path = file });
    }

    private async Task InsertMediaAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        foreach (var e in new[] { ".mp4", ".mov", ".m4v", ".mkv", ".webm", ".mp3", ".m4a", ".wav", ".flac", ".ogg" }) picker.FileTypeFilter.Add(e);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _shell.Hwnd);
        var f = await picker.PickSingleFileAsync();
        if (f is null) return;
        bool audio = f.FileType.ToLowerInvariant() is ".mp3" or ".m4a" or ".wav" or ".flac" or ".ogg";
        Run(audio ? "insert.audio" : "insert.video", new { path = f.Path });
        Toast("Media is embedded in the presentation. Playback during the show needs PowerPoint or another installed engine for now.");
    }

    /// <summary>Inserts a screenshot (from NativeWrite Capture) into the current slide or a new one.</summary>
    public void InsertScreenshot(string pngPath, bool newSlide)
    {
        if (newSlide) Run("slide.new", new { layout = "blank", at = _canvas.State.Slide + 1 });
        var st = _canvas.State;
        Run("insert.picture", new { path = pngPath, rect = new[] { 0.0, 0.0, st.SlideWidth, st.SlideHeight } });
    }

    // ---- Slides -----------------------------------------------------------------------------------

    private static readonly (string Kind, string Label)[] Layouts =
    {
        ("title", "Title slide"), ("titleAndContent", "Title and content"), ("sectionHeader", "Section header"), ("twoContent", "Two content"),
        ("comparison", "Comparison"), ("titleOnly", "Title only"), ("blank", "Blank"), ("contentWithCaption", "Content with caption"), ("pictureWithCaption", "Picture with caption"),
    };

    private void ShowLayoutMenu(FrameworkElement anchor, int? at)
    {
        var m = new MenuFlyout();
        foreach (var (kind, label) in Layouts)
            Menus.Add(m, label, "", () => { if (at is { } i) Run("slide.new", new { layout = kind, at = i }); else Run("slide.layout", new { layout = kind }); });
        m.ShowAt(anchor);
    }

    private void ToggleSidebar() => _sidebar.Visibility = _sidebar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private async Task RefreshThumbnailsAsync()
    {
        var st = _canvas.State;
        int gen = ++_thumbGen;
        // Rebuild the list structure (cheap), then render only changed slides off the UI thread.
        while (_thumbs.Children.Count > st.SlideCount) _thumbs.Children.RemoveAt(_thumbs.Children.Count - 1);
        for (int i = 0; i < st.SlideCount; i++)
        {
            if (i >= _thumbs.Children.Count) _thumbs.Children.Add(MakeThumb(i));
            var b = (Button)_thumbs.Children[i];
            var stack = (StackPanel)b.Content;
            var frame = (Border)stack.Children[0];
            frame.BorderBrush = new SolidColorBrush(i == st.Slide ? Theme.Accent : Theme.Divider);
            frame.BorderThickness = new Thickness(i == st.Slide ? 2 : 1);
            frame.Opacity = i < st.Hidden.Count && st.Hidden[i] ? 0.45 : 1;
            ((TextBlock)stack.Children[1]).Text = $"{i + 1}" + (i < st.Hidden.Count && st.Hidden[i] ? " (hidden)" : "");
            frame.Height = 186 * st.SlideHeight / Math.Max(1, st.SlideWidth);
        }
        using var snap = _engine.Snapshot();
        if (snap is null) return;
        int w = 320, h = (int)(320 * snap.SlideHeightPt / Math.Max(1, snap.SlideWidthPt));
        for (int i = 0; i < st.SlideCount && i < st.SlideKeys.Count; i++)
        {
            if (gen != _thumbGen) return;
            var key = st.SlideKeys[i];
            var frame = (Border)((StackPanel)((Button)_thumbs.Children[i]).Content).Children[0];
            if (!_thumbCache.TryGetValue(key, out var img))
            {
                int index = i;
                var px = await Task.Run(() => snap.Render(index, w, h));
                if (px is null || gen != _thumbGen) continue;
                img = await ToBitmapAsync(px, w, h);
                _thumbCache[key] = img;
            }
            if (frame.Child is not Image im || im.Source != img) frame.Child = new Image { Source = img, Stretch = Stretch.Uniform };
        }
        // Forget thumbnails of slides that no longer exist.
        foreach (var k in _thumbCache.Keys.Except(st.SlideKeys).ToList()) _thumbCache.Remove(k);
    }

    private static async Task<BitmapImage> ToBitmapAsync(byte[] rgba, int w, int h)
    {
        var bgra = new byte[rgba.Length];
        for (int i = 0; i < rgba.Length; i += 4) { bgra[i] = rgba[i + 2]; bgra[i + 1] = rgba[i + 1]; bgra[i + 2] = rgba[i]; bgra[i + 3] = 255; }
        using var ms = new MemoryStream();
        NativeWrite.Core.Imaging.PngEncoder.EncodeBgra(ms, bgra, w, h, w * 4);
        ms.Position = 0;
        var img = new BitmapImage();
        await img.SetSourceAsync(ms.AsRandomAccessStream());
        return img;
    }

    private Button MakeThumb(int index)
    {
        var frame = new Border { Width = 186, Background = new SolidColorBrush(Colors.White), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
        var label = Theme.Text($"{index + 1}", 11, color: Theme.TextSecondary);
        var b = new Button { Content = new StackPanel { Spacing = 3, Children = { frame, label } }, Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, $"Slide {index + 1}");
        b.Click += (_, _) => { Run("slide.go", new { index = IndexOf(b) }); _canvas.Focus(FocusState.Programmatic); };
        var m = new MenuFlyout();
        Menus.Add(m, "New slide after", Glyphs.Add, () => Run("slide.new", new { layout = "titleAndContent", at = IndexOf(b) + 1 }));
        Menus.Add(m, "Duplicate", Glyphs.Duplicate, () => Run("slide.duplicate", new { index = IndexOf(b) }));
        Menus.Add(m, "Hide / show in slide show", "", () => Run("slide.hide", new { index = IndexOf(b) }));
        Menus.Add(m, "Move up", Glyphs.MoveUp, () => { int i = IndexOf(b); if (i > 0) Run("slide.move", new { from = i, to = i - 1 }); });
        Menus.Add(m, "Move down", Glyphs.MoveDown, () => { int i = IndexOf(b); if (i < _canvas.State.SlideCount - 1) Run("slide.move", new { from = i, to = i + 1 }); });
        m.Items.Add(new MenuFlyoutSeparator());
        Menus.Add(m, "Delete slide", Glyphs.Delete, () => Run("slide.delete", new { index = IndexOf(b) }));
        b.ContextFlyout = m;
        // Drag to reorder.
        b.CanDrag = true; b.AllowDrop = true;
        b.DragStarting += (_, e) => { _dragFrom = IndexOf(b); e.Data.SetText("slide"); };
        b.DragOver += (_, e) => { if (_dragFrom >= 0) e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move; };
        b.Drop += (_, _) => { int to = IndexOf(b); if (_dragFrom >= 0 && _dragFrom != to) Run("slide.move", new { from = _dragFrom, to }); _dragFrom = -1; };
        return b;
    }

    private int _dragFrom = -1;
    private int IndexOf(Button b) => _thumbs.Children.IndexOf(b);

    private void ShowCanvasMenu(Windows.Foundation.Point at)
    {
        var m = new MenuFlyout();
        Menus.Add(m, "Cut", Glyphs.Cut, () => Run("edit.cut"));
        Menus.Add(m, "Copy", Glyphs.Copy, () => Run("edit.copy"));
        Menus.Add(m, "Paste", Glyphs.Paste, () => Run("edit.paste"));
        Menus.Add(m, "Duplicate", Glyphs.Duplicate, () => Run("edit.duplicate"));
        Menus.Add(m, "Delete", Glyphs.Delete, () => Run("edit.delete"));
        m.Items.Add(new MenuFlyoutSeparator());
        Menus.Add(m, "Bring to front", "", () => Run("arrange.bringToFront"));
        Menus.Add(m, "Send to back", "", () => Run("arrange.sendToBack"));
        Menus.Add(m, "Add animation…", "", () => ToggleRight("animations", forceOpen: true));
        m.ShowAt(_canvas, at);
    }

    // ---- Notes ------------------------------------------------------------------------------------

    private int _lastNotesSlide = -1;

    private void LoadNotes()
    {
        var r = _engine.TryExecute("slide.inspect", null, out _);
        _notes.Text = r?["notes"]?.GetValue<string>() ?? "";
        _lastNotesSlide = _canvas.State.Slide;
    }

    private void SaveNotes()
    {
        var current = _engine.TryExecute("slide.inspect", null, out _)?["notes"]?.GetValue<string>() ?? "";
        if (current != _notes.Text) Run("slide.notes", new { text = _notes.Text });
    }

    // ---- Right panel: animations / transitions / design ------------------------------------------------

    private void ToggleRight(string tab, bool forceOpen = false)
    {
        bool open = forceOpen || _rightPanel.Visibility != Visibility.Visible || _rightTab != tab;
        _rightTab = open ? tab : "";
        _rightPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (!open) return;
        switch (tab)
        {
            case "animations": BuildAnimationsPanel(); break;
            case "transitions": BuildTransitionsPanel(); break;
            case "design": BuildDesignPanel(); break;
        }
    }

    private JsonArray? _effects, _transitions;

    private void BuildAnimationsPanel()
    {
        _effects ??= _engine.TryExecute("animation.list", null, out _) as JsonArray;
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Theme.Text("Animations", 17, bold: true));
        var anims = _engine.TryExecute("animation.get", null, out _) as JsonArray ?? new JsonArray();
        var add = new Button { Content = "Add animation to selection", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = _canvas.State.Selection.Count > 0, CornerRadius = new CornerRadius(16) };
        add.Click += (_, _) =>
        {
            var m = new MenuFlyout();
            foreach (var group in (_effects ?? new JsonArray()).OfType<JsonObject>().GroupBy(e => e["class"]?.GetValue<string>() ?? ""))
            {
                var sub = new MenuFlyoutSubItem { Text = group.Key switch { "entr" => "Entrance", "emph" => "Emphasis", "exit" => "Exit", "path" => "Motion path", _ => group.Key } };
                foreach (var e in group)
                {
                    var id = e["id"]!.GetValue<string>();
                    var cls = group.Key switch { "entr" => "entrance", "emph" => "emphasis", "exit" => "exit", "path" => "path", _ => group.Key };
                    var item = new MenuFlyoutItem { Text = e["label"]?.GetValue<string>() ?? id };
                    item.Click += (_, _) => { Run("animation.add", new { effect = id, @class = cls }); BuildAnimationsPanel(); };
                    sub.Items.Add(item);
                }
                m.Items.Add(sub);
            }
            m.ShowAt(add);
        };
        panel.Children.Add(add);
        if (anims.Count == 0) panel.Children.Add(Theme.Text("No animations on this slide. Select an object and add one.", 13, color: Theme.TextSecondary));
        for (int i = 0; i < anims.Count; i++)
        {
            int index = i;
            var a = anims[i]!;
            string effect = a["effect"]?.GetValue<string>() ?? "?";
            string start = a["start"]?.GetValue<string>() ?? "onClick";
            string cls = a["class"]?.GetValue<string>() ?? "";
            var card = new StackPanel { Spacing = 6 };
            var titleRow = new Grid();
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            titleRow.Children.Add(Theme.Text($"{i + 1}. {effect} · {cls}", 14, bold: true));
            var btns = new StackPanel { Orientation = Orientation.Horizontal };
            var up = new ToolButton(Glyphs.MoveUp, "Earlier", 28, 11); up.Click += (_, _) => { if (index > 0) Run("animation.move", new { index, to = index - 1 }); BuildAnimationsPanel(); };
            var down = new ToolButton(Glyphs.MoveDown, "Later", 28, 11); down.Click += (_, _) => { if (index < anims.Count - 1) Run("animation.move", new { index, to = index + 1 }); BuildAnimationsPanel(); };
            var del = new ToolButton(Glyphs.Delete, "Remove", 28, 11); del.Click += (_, _) => { Run("animation.remove", new { index }); BuildAnimationsPanel(); };
            btns.Children.Add(up); btns.Children.Add(down); btns.Children.Add(del);
            SetColumn(btns, 1); titleRow.Children.Add(btns);
            card.Children.Add(titleRow);
            var startBox = new ComboBox { Items = { "On click", "With previous", "After previous" }, SelectedIndex = start switch { "withPrevious" => 1, "afterPrevious" => 2, _ => 0 }, HorizontalAlignment = HorizontalAlignment.Stretch };
            startBox.SelectionChanged += (_, _) => Run("animation.timing", new { index, start = startBox.SelectedIndex switch { 1 => "withPrevious", 2 => "afterPrevious", _ => "onClick" } });
            var dur = new NumberBox { Header = "Duration (s)", Value = (a["durationMs"]?.GetValue<double>() ?? 500) / 1000, Minimum = 0.05, Maximum = 60, SmallChange = 0.25, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            dur.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) Run("animation.timing", new { index, duration = (int)(e.NewValue * 1000) }); };
            var delay = new NumberBox { Header = "Delay (s)", Value = (a["delayMs"]?.GetValue<double>() ?? 0) / 1000, Minimum = 0, Maximum = 60, SmallChange = 0.25, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            delay.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) Run("animation.timing", new { index, delay = (int)(e.NewValue * 1000) }); };
            var repeat = new NumberBox { Header = "Repeat", Value = a["repeat"]?.GetValue<double>() ?? 1, Minimum = 1, Maximum = 99, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
            repeat.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) Run("animation.timing", new { index, repeat = (int)e.NewValue }); };
            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(dur); SetColumn(delay, 1); grid.Children.Add(delay); SetColumn(repeat, 2); grid.Children.Add(repeat);
            card.Children.Add(startBox);
            card.Children.Add(grid);
            panel.Children.Add(new Border { Child = card, Background = new SolidColorBrush(Theme.Workspace), CornerRadius = new CornerRadius(12), Padding = new Thickness(10) });
        }
        var preview = new Button { Content = "Preview this slide", HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(16) };
        preview.Click += (_, _) => _ = PresentAsync(_canvas.State.Slide, preview: true);
        panel.Children.Add(preview);
        _rightContent.Content = panel;
    }

    private void BuildTransitionsPanel()
    {
        _transitions ??= _engine.TryExecute("transition.list", null, out _) as JsonArray;
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Theme.Text("Transition", 17, bold: true));
        var current = _engine.TryExecute("slide.inspect", null, out _)?["transition"];
        string currentKind = current?["kind"]?.GetValue<string>() ?? "none";
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 88, ItemHeight = 40, MaximumRowsOrColumns = 3 };
        foreach (var t in (_transitions ?? new JsonArray()).OfType<JsonObject>())
        {
            var id = t["id"]!.GetValue<string>();
            var b = new Button
            {
                Content = Theme.Text(t["label"]?.GetValue<string>() ?? id, 12), Width = 84, Height = 36, CornerRadius = new CornerRadius(10), Padding = new Thickness(2),
                Background = new SolidColorBrush(id == currentKind ? Theme.AccentSoft : Theme.Workspace), BorderThickness = new Thickness(id == currentKind ? 1.5 : 0), BorderBrush = new SolidColorBrush(Theme.Accent),
            };
            b.Click += (_, _) => { Run("transition.set", new { kind = id }); BuildTransitionsPanel(); };
            grid.Children.Add(b);
        }
        panel.Children.Add(grid);
        var dur = new NumberBox { Header = "Duration (s)", Value = (current?["durationMs"]?.GetValue<double>() ?? 700) / 1000, Minimum = 0, Maximum = 60, SmallChange = 0.25, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        dur.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) Run("transition.timing", new { duration = (int)(e.NewValue * 1000) }); };
        var onClick = new ToggleSwitch { Header = "Advance on click", IsOn = current?["advanceOnClick"]?.GetValue<bool>() ?? true };
        onClick.Toggled += (_, _) => Run("transition.timing", new { onClick = onClick.IsOn });
        var after = new NumberBox { Header = "Advance automatically after (s, 0 = off)", Value = (current?["advanceAfterMs"]?.GetValue<double>() ?? 0) / 1000, Minimum = 0, Maximum = 3600, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        after.ValueChanged += (_, e) =>
        {
            if (double.IsNaN(e.NewValue)) return;
            if (e.NewValue <= 0) Run("transition.timing", new JsonObject { ["after"] = null });
            else Run("transition.timing", new { after = (int)(e.NewValue * 1000) });
        };
        var all = new Button { Content = "Apply to all slides", HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(16) };
        all.Click += (_, _) => { Run("transition.applyAll"); Toast("Transition applied to every slide"); };
        var preview = new Button { Content = "Preview", HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(16) };
        preview.Click += (_, _) => _ = PresentAsync(Math.Max(0, _canvas.State.Slide - 1), preview: true);
        foreach (var e in new UIElement[] { dur, onClick, after, all, preview }) panel.Children.Add(e);
        _rightContent.Content = panel;
    }

    private void BuildDesignPanel()
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Theme.Text("Design", 17, bold: true));
        var themes = _engine.TryExecute("design.themes", null, out _);
        panel.Children.Add(Theme.Text("Theme", 13, color: Theme.TextSecondary));
        var tgrid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 132, ItemHeight = 40, MaximumRowsOrColumns = 2 };
        foreach (var t in (themes?["themes"] as JsonArray ?? new JsonArray()))
        {
            var name = t is JsonObject o ? o["name"]?.GetValue<string>() ?? "" : t?.GetValue<string>() ?? "";
            if (name.Length == 0) continue;
            var b = new Button { Content = Theme.Text(name, 12), Width = 128, Height = 36, CornerRadius = new CornerRadius(10) };
            b.Click += (_, _) => Run("design.theme", new { name });
            tgrid.Children.Add(b);
        }
        panel.Children.Add(tgrid);
        panel.Children.Add(Theme.Text("Slide size", 13, color: Theme.TextSecondary));
        foreach (var (label, args) in new (string, object)[] { ("Widescreen 16:9", new { preset = "widescreen" }), ("Standard 4:3", new { preset = "standard" }), ("Portrait (A4)", new { w = 595.3, h = 841.9, orientation = "portrait" }) })
        {
            var b = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(12) };
            b.Click += (_, _) => Run("design.slideSize", args);
            panel.Children.Add(b);
        }
        var custom = new Button { Content = "Custom size…", HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(12) };
        custom.Click += (_, _) =>
        {
            var w = new NumberBox { Header = "Width (cm)", Value = 33.87, Minimum = 2.5, Maximum = 142 };
            var h = new NumberBox { Header = "Height (cm)", Value = 19.05, Minimum = 2.5, Maximum = 142 };
            var ok = new Button { Content = "Apply" };
            var fly = new Flyout { Content = new StackPanel { Spacing = 8, Children = { w, h, ok } } };
            ok.Click += (_, _) => { Run("design.slideSize", new { w = w.Value / 2.54 * 72, h = h.Value / 2.54 * 72 }); fly.Hide(); };
            fly.ShowAt(custom);
        };
        panel.Children.Add(custom);
        panel.Children.Add(Theme.Text("Background", 13, color: Theme.TextSecondary));
        var bg = new Button { Content = "Background colour…", HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(12) };
        bg.Click += (_, _) => PickColor(bg, c => Run("design.background", new { color = c }));
        var bgAll = new Button { Content = "Use this background on all slides", HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(12) };
        bgAll.Click += (_, _) => PickColor(bgAll, c => Run("design.background", new { color = c, all = true }));
        panel.Children.Add(bg);
        panel.Children.Add(bgAll);
        _rightContent.Content = panel;
    }

    // ---- Present -----------------------------------------------------------------------------------

    private void ShowPresentMenu(FrameworkElement anchor)
    {
        var m = new MenuFlyout();
        Menus.Add(m, "From the beginning (F5)", "", () => _ = PresentAsync(0));
        Menus.Add(m, "From this slide (Shift+F5)", "", () => _ = PresentAsync(_canvas.State.Slide));
        Menus.Add(m, "In a window", "", () => _ = PresentAsync(_canvas.State.Slide, windowed: true));
        m.Items.Add(new MenuFlyoutSeparator());
        var engines = new MenuFlyoutSubItem { Text = "Slide-show engine" };
        foreach (var p in ProviderDetection.DetectAll().Where(p => p.Capabilities.HasFlag(ProviderCapabilities.Play)))
        {
            var item = new ToggleMenuFlyoutItem { Text = p.Name + (p.Available ? "" : " (not installed)"), IsEnabled = p.Available, IsChecked = (_shell.Prefs.PreferredPresentationEngine ?? "") == p.Kind.ToString() };
            item.Click += (_, _) => { _shell.Prefs.PreferredPresentationEngine = p.Kind.ToString(); _shell.SavePreferences(); };
            engines.Items.Add(item);
        }
        var auto = new ToggleMenuFlyoutItem { Text = "Automatic (PowerPoint when installed)", IsChecked = _shell.Prefs.PreferredPresentationEngine is null };
        auto.Click += (_, _) => { _shell.Prefs.PreferredPresentationEngine = null; _shell.SavePreferences(); };
        engines.Items.Insert(0, auto);
        m.Items.Add(engines);
        var presenter = new ToggleMenuFlyoutItem { Text = "Presenter view on a second display", IsChecked = _shell.Prefs.PresenterViewOnSecondDisplay };
        presenter.Click += (_, _) => { _shell.Prefs.PresenterViewOnSecondDisplay = presenter.IsChecked; _shell.SavePreferences(); };
        m.Items.Add(presenter);
        m.ShowAt(anchor);
    }

    /// <summary>Starts the slide show with the preferred engine, falling back automatically.</summary>
    public async Task PresentAsync(int fromSlide, bool windowed = false, bool preview = false)
    {
        SaveNotes();
        var st = _engine.State;
        Annotations ??= new SlideAnnotations(st.Title, st.SlideIds, st.SlideWidth, st.SlideHeight);
        Annotations.Sync(st.SlideIds, st.SlideWidth, st.SlideHeight);
        ProviderKind? preferred = Enum.TryParse<ProviderKind>(_shell.Prefs.PreferredPresentationEngine, out var pk) ? pk : null;
        var candidates = ProviderSelector.PlaybackCandidates(ProviderDetection.DetectAll(), preview ? ProviderKind.Integrated : preferred);
        // External engines play the saved file: make sure it is on disk and current.
        var (started, failures) = await ProviderSelector.StartWithFallbackAsync(candidates, async p =>
        {
            if (p.Kind == ProviderKind.Integrated)
            {
                var show = new ShowWindow(_shell, this, Annotations, fromSlide, windowed || preview);
                return show.Start() ? null : "the built-in engine could not start the show";
            }
            if (st.Path is null || st.Dirty)
            {
                if (st.Path is null) return "save the presentation first to play it in " + p.Name;
                if (!await SaveAsync()) return "the presentation could not be saved";
            }
            return await ExternalShow.StartAsync(_shell, p, _engine.State.Path!, fromSlide, Annotations, this);
        });
        if (started is null)
            await DependencyGuide.ShowAsync(_shell, st.Path, failures.Select(f => $"{f.Provider.Name}: {f.Reason}").ToList());
        else if (failures.Count > 0)
            Toast($"Playing in {started.Name} ({string.Join("; ", failures.Select(f => $"{f.Provider.Name}: {f.Reason}"))})");
    }

    // ---- Files -------------------------------------------------------------------------------------

    public async Task<bool> SaveAsync(bool saveAs = false)
    {
        var st = _engine.State;
        string? path = st.Path;
        bool legacy = path is not null && System.IO.Path.GetExtension(path).ToLowerInvariant() is ".ppt" or ".pps" or ".pot" or ".odp";
        if (saveAs || path is null || legacy)
        {
            path = await Pickers.PickSaveAsync(_shell.Hwnd, System.IO.Path.GetFileNameWithoutExtension(st.Title), "PowerPoint presentation", ".pptx");
            if (path is null) return false;
        }
        var r = _engine.TryExecute(path == st.Path ? "file.save" : "file.saveAs", path == st.Path ? null : new { path }, out var error);
        _canvas.Refresh();
        if (error is not null) { await Message("Couldn't save", error); return false; }
        _shell.Prefs.TouchRecent(path, DocumentKind.Presentation);
        _shell.SavePreferences();
        Toast("Saved");
        return true;
    }

    private void ShowMoreMenu(FrameworkElement anchor)
    {
        var m = new MenuFlyout();
        Menus.Add(m, "Save as…", Glyphs.Save, () => _ = SaveAsync(saveAs: true));
        Menus.Add(m, "Export as PDF…", Glyphs.Pdf, async () =>
        {
            var p = await Pickers.PickSaveAsync(_shell.Hwnd, _canvas.State.Title, "PDF document", ".pdf");
            if (p is not null) { Run("file.export", new { path = p, format = "pdf" }); Toast("Exported PDF"); }
        });
        Menus.Add(m, "Export this slide as PNG…", Glyphs.Image, async () =>
        {
            var p = await Pickers.PickSaveAsync(_shell.Hwnd, $"{_canvas.State.Title} - slide {_canvas.State.Slide + 1}", "PNG image", ".png");
            if (p is not null) { Run("file.export", new { path = p, format = "png", slide = _canvas.State.Slide, scale = 2.0 }); Toast("Exported"); }
        });
        Menus.Add(m, "Export all slides as images…", Glyphs.Image, async () =>
        {
            var folder = await Pickers.PickFolderAsync(_shell.Hwnd);
            if (folder is null) return;
            using var snap = _engine.Snapshot();
            if (snap is null) return;
            int w = 1920, h = (int)(1920 * snap.SlideHeightPt / Math.Max(1, snap.SlideWidthPt));
            await Task.Run(() =>
            {
                for (int i = 0; i < snap.SlideCount; i++)
                {
                    var px = snap.Render(i, w, h);
                    if (px is null) continue;
                    var bgra = new byte[px.Length];
                    for (int k = 0; k < px.Length; k += 4) { bgra[k] = px[k + 2]; bgra[k + 1] = px[k + 1]; bgra[k + 2] = px[k]; bgra[k + 3] = 255; }
                    using var fs = File.Create(System.IO.Path.Combine(folder, $"Slide {i + 1}.png"));
                    NativeWrite.Core.Imaging.PngEncoder.EncodeBgra(fs, bgra, w, h, w * 4);
                }
            });
            Toast($"Exported {snap.SlideCount} slides");
        });
        Menus.Add(m, "Insert slides from another presentation…", Glyphs.Add, async () =>
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            foreach (var e in new[] { ".pptx", ".ppt", ".potx", ".ppsx" }) picker.FileTypeFilter.Add(e);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _shell.Hwnd);
            var f = await picker.PickSingleFileAsync();
            if (f is not null) Run("slide.reuse", new { path = f.Path, at = _canvas.State.Slide + 1 });
        });
        m.Items.Add(new MenuFlyoutSeparator());
        Menus.Add(m, "Make NativeWrite my presentation app", "", () => _ = Platform.FileAssociations.OpenDefaultAppsSettingsAsync());
        Menus.Add(m, "Show in File Explorer", Glyphs.Folder, () => { if (_canvas.State.Path is { } p) Platform.ShellIntegration.RevealInExplorer(p); });
        m.ShowAt(anchor);
    }

    // ---- Keyboard --------------------------------------------------------------------------------

    private void RegisterShortcuts()
    {
        void K(VirtualKey key, VirtualKeyModifiers mods, Action a)
        {
            var acc = new KeyboardAccelerator { Key = key, Modifiers = mods };
            acc.Invoked += (_, e) => { a(); e.Handled = true; };
            KeyboardAccelerators.Add(acc);
            KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden; // no "Ctrl+Z" tooltips over the page
        }
        K(VirtualKey.F5, VirtualKeyModifiers.None, () => _ = PresentAsync(0));
        K(VirtualKey.F5, VirtualKeyModifiers.Shift, () => _ = PresentAsync(_canvas.State.Slide));
        K(VirtualKey.S, VirtualKeyModifiers.Control, () => _ = SaveAsync());
        K(VirtualKey.S, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => _ = SaveAsync(saveAs: true));
        K(VirtualKey.M, VirtualKeyModifiers.Control, () => Run("slide.new", new { layout = "titleAndContent", at = _canvas.State.Slide + 1 }));
    }

    // ---- Lifecycle ---------------------------------------------------------------------------------

    public async Task<bool> ConfirmCloseAsync()
    {
        SaveNotes();
        if (!_engine.State.Dirty) return true;
        var d = new ContentDialog
        {
            Title = "Save changes to this presentation?", PrimaryButtonText = "Save", SecondaryButtonText = "Don't save", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary, XamlRoot = XamlRoot,
        };
        var r = await d.ShowAsync();
        if (r == ContentDialogResult.Primary) return await SaveAsync();
        return r == ContentDialogResult.Secondary;
    }

    public ValueTask DisposeAsync()
    {
        _canvas.Dispose();
        _engine.Dispose();
        return ValueTask.CompletedTask;
    }

    internal void Toast(string message)
    {
        var bar = new InfoBar { Message = message, IsOpen = true, Severity = InfoBarSeverity.Informational, IsClosable = true, Margin = new Thickness(16), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, MaxWidth = 640 };
        SetRow(bar, 2);
        Children.Add(bar);
        var t = DispatcherQueue.CreateTimer();
        t.Interval = TimeSpan.FromSeconds(4);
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
