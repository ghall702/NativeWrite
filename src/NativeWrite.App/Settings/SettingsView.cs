using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NativeWrite.App.Controls;
using NativeWrite.App.Platform;
using NativeWrite.App.Services;
using NativeWrite.App.Shell;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Input;
using NativeWrite.Core.Profiles;
using NativeWrite.Core.Settings;
using NativeWrite.Storage;

namespace NativeWrite.App.SettingsUi;

public sealed class SettingsView : Grid
{
    private readonly MainWindow _shell;
    private readonly AppPreferences _p;
    private readonly Action _close;
    private readonly TextBlock _libraryPath;

    public SettingsView(MainWindow shell, Action close)
    {
        _shell = shell;
        _p = shell.Prefs;
        _close = close;
        Background = new SolidColorBrush(Theme.Workspace);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid { Height = 52, Background = new SolidColorBrush(Theme.Surface), Padding = new Thickness(4, 0, 0, 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(shell.CaptionButtonsWidth) });
        var back = new ToolButton(Glyphs.Back, "Back", 44, 16);
        back.Click += (_, _) => { _shell.SavePreferences(); _close(); };
        header.Children.Add(back);
        var title = Theme.Text("Settings", 18, bold: true); title.Margin = new Thickness(8, 0, 0, 0);
        SetColumn(title, 1); header.Children.Add(title);
        var drag = new Border { Background = new SolidColorBrush(Colors.Transparent) };
        SetColumn(drag, 2); header.Children.Add(drag);
        Children.Add(header);
        Loaded += (_, _) => shell.SetTitleBarDragRegion(drag);

        var body = new StackPanel { Spacing = 16, MaxWidth = 760, Padding = new Thickness(24, 20, 24, 48) };

        // ---- Device ----
        var device = Section(body, "Device");
        var profile = new RadioButtons { Header = "Device type" };
        foreach (var k in new[] { DeviceProfileKind.Tablet, DeviceProfileKind.Smartboard, DeviceProfileKind.Desktop }) profile.Items.Add(DeviceProfile.For(k).DisplayName);
        profile.SelectedIndex = (int)_p.Profile;
        profile.SelectionChanged += (_, _) => { _p.Profile = (DeviceProfileKind)profile.SelectedIndex; Changed("Layout updates when you reopen a note."); };
        device.Children.Add(profile);
        var hw = HardwareDetector.Detect();
        var (rec, why) = ProfileRecommender.Recommend(hw);
        device.Children.Add(Note($"Recommended for this device: {DeviceProfile.For(rec).DisplayName} ({why})."));

        var left = new ToggleSwitch { Header = "Left-handed layout", IsOn = _p.Handedness == Handedness.Left };
        left.Toggled += (_, _) => { _p.Handedness = left.IsOn ? Handedness.Left : Handedness.Right; Changed(); };
        device.Children.Add(left);

        var scale = new Slider { Header = "Toolbar size", Minimum = 0.8, Maximum = 1.6, StepFrequency = 0.1, Value = _p.ToolbarScale, MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left };
        scale.ValueChanged += (_, e) => { _p.ToolbarScale = e.NewValue; Changed(); };
        device.Children.Add(scale);

        var placement = new ComboBox { Header = "Toolbar position", Items = { "Automatic", "Top", "Bottom" }, SelectedIndex = _p.ToolbarPlacement is null ? 0 : (int)_p.ToolbarPlacement + 1 };
        placement.SelectionChanged += (_, _) => { _p.ToolbarPlacement = placement.SelectedIndex == 0 ? null : (ToolbarPlacement)(placement.SelectedIndex - 1); Changed(); };
        device.Children.Add(placement);

        // ---- Pen & touch ----
        var input = Section(body, "Pen and touch");
        var profileInput = DeviceProfile.For(_p.Profile).Input;
        var finger = new ToggleSwitch { Header = "Draw with finger (for devices without an active pen, and smartboard pens that act as touch)", IsOn = _p.FingerDrawing ?? profileInput.TouchDraws };
        finger.Toggled += (_, _) => { _p.FingerDrawing = finger.IsOn; Changed(); };
        input.Children.Add(finger);
        var mouse = new ToggleSwitch { Header = "Draw with mouse (otherwise the mouse scrolls)", IsOn = _p.MouseDrawing ?? profileInput.MouseDraws };
        mouse.Toggled += (_, _) => { _p.MouseDrawing = mouse.IsOn; Changed(); };
        input.Children.Add(mouse);
        var barrel = new ComboBox { Header = "Pen side button", Items = { "Does nothing", "Erases while held", "Selects while held" }, SelectedIndex = (int)_p.BarrelButton };
        barrel.SelectionChanged += (_, _) => { _p.BarrelButton = (BarrelButtonAction)barrel.SelectedIndex; Changed(); };
        input.Children.Add(barrel);
        var curve = new ComboBox { Header = "Pressure sensitivity", Items = { "Soft (light touch)", "Normal", "Firm" }, SelectedIndex = _p.PressureCurve switch { "soft" => 0, "firm" => 2, _ => 1 } };
        curve.SelectionChanged += (_, _) =>
        {
            _p.PressureCurve = curve.SelectedIndex switch { 0 => "soft", 2 => "firm", _ => "normal" };
            StrokeGeometryBuilder.PressureCurve = PressureCurve.FromPreset(_p.PressureCurve);
            Changed();
        };
        input.Children.Add(curve);
        input.Children.Add(Note("Pressure is only used when your pen reports it — NativeWrite never simulates pressure. Palm rejection ignores touches while your pen is writing or hovering."));

        // ---- New notes ----
        BuildNewNoteDefaults(Section(body, "New notes"));

        // ---- Library ----
        var lib = Section(body, "Notes library");
        _libraryPath = Theme.Text(shell.Library.Root, 14);
        _libraryPath.TextWrapping = TextWrapping.Wrap;
        lib.Children.Add(Note("All notes are saved as .nwnote files in this folder (with their created and edited dates). Copy the folder to take your notes to another computer, then choose it here."));
        lib.Children.Add(_libraryPath);
        var libButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var moveLib = new Button { Content = "Move library…" };
        moveLib.Click += async (_, _) => await MoveLibraryAsync();
        var useLib = new Button { Content = "Use a different folder…" };
        useLib.Click += async (_, _) =>
        {
            var folder = await Pickers.PickFolderAsync(shell.Hwnd);
            if (folder is null) return;
            await _shell.ShowLibraryAsync();
            _shell.ChangeLibrary(folder);
            _libraryPath.Text = _shell.Library.Root;
        };
        var openLib = new Button { Content = "Open in File Explorer" };
        openLib.Click += (_, _) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_shell.Library.Root) { UseShellExecute = true });
        libButtons.Children.Add(moveLib); libButtons.Children.Add(useLib); libButtons.Children.Add(openLib);
        lib.Children.Add(libButtons);

        // ---- PDFs and presentations ----
        var docs = Section(body, "PDFs and presentations");
        docs.Children.Add(Note("NativeWrite registers itself for PDF and presentation files so it appears in “Open with” and in Windows Default apps. Windows keeps the choice of default app with you — NativeWrite never changes it on its own."));
        var makeDefault = new Button { Content = "Make NativeWrite my default PDF viewer…" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(makeDefault, "Make NativeWrite my default PDF viewer (opens Windows Default apps)");
        makeDefault.Click += async (_, _) => await FileAssociations.OpenDefaultAppsSettingsAsync();
        docs.Children.Add(makeDefault);
        docs.Children.Add(Note("This opens Windows Settings › Default apps › NativeWrite. Choose NativeWrite for .pdf there (and for .pptx if you like)."));
        var openMode = new ComboBox
        {
            Header = "When I open a PDF", MinWidth = 320,
            Items = { "Ask me each time", "Edit the PDF itself", "Work on a copy (keep the original untouched)" },
            SelectedIndex = (int)_p.PdfOpenDefault,
        };
        openMode.SelectionChanged += (_, _) => { _p.PdfOpenDefault = (PdfOpenMode)Math.Max(0, openMode.SelectedIndex); Changed(); };
        docs.Children.Add(openMode);
        var forget = new Button { Content = $"Forget remembered PDF choices" };
        forget.Click += (_, _) => { _p.PdfOpenChoices.Clear(); Changed(); forget.Content = "Forgotten ✓"; };
        docs.Children.Add(forget);
        var autoPdf = new ToggleSwitch { Header = "Save my handwriting into the PDF automatically (the file itself updates — great for OneDrive)", IsOn = _p.AutoSavePdfs };
        autoPdf.Toggled += (_, _) => { _p.AutoSavePdfs = autoPdf.IsOn; Changed(); };
        docs.Children.Add(autoPdf);
        docs.Children.Add(Note("Changes are written a moment after you stop writing, as standard PDF annotations that Edge, Acrobat and other apps show. If the PDF was changed on another device while open here, NativeWrite asks before overwriting it."));
        var pdfBar = new ToggleSwitch { Header = "Show the handwriting toolbar when opening PDFs", IsOn = _p.PdfToolbarVisible };
        pdfBar.Toggled += (_, _) => { _p.PdfToolbarVisible = pdfBar.IsOn; Changed(); };
        docs.Children.Add(pdfBar);
        var engines = Presenter.ProviderDetection.DetectAll();
        var engine = new ComboBox { Header = "Play slide shows with", MinWidth = 320 };
        engine.Items.Add("Automatic (PowerPoint when installed, otherwise NativeWrite)");
        var kinds = new List<string?> { null };
        foreach (var e in engines)
        {
            engine.Items.Add(e.Name + (e.Available ? "" : " — not installed"));
            kinds.Add(e.Kind.ToString());
        }
        engine.SelectedIndex = Math.Max(0, kinds.IndexOf(_p.PreferredPresentationEngine));
        engine.SelectionChanged += (_, _) => { _p.PreferredPresentationEngine = kinds[Math.Max(0, engine.SelectedIndex)]; Changed(); };
        docs.Children.Add(engine);
        docs.Children.Add(Note("If the chosen engine can't play a file, NativeWrite falls back to the next available one. Ink you draw during a show is kept per slide whichever engine plays it."));
        var presenter = new ToggleSwitch { Header = "Use presenter view when a second display is connected", IsOn = _p.PresenterViewOnSecondDisplay };
        presenter.Toggled += (_, _) => { _p.PresenterViewOnSecondDisplay = presenter.IsOn; Changed(); };
        docs.Children.Add(presenter);
        var barBottom = new ToggleSwitch { Header = "Slide-show toolbar at the bottom of the screen", IsOn = _p.ShowToolbarAtBottom };
        barBottom.Toggled += (_, _) => { _p.ShowToolbarAtBottom = barBottom.IsOn; Changed(); };
        docs.Children.Add(barBottom);
        var guide = new HyperlinkButton { Content = "Presentation engines and downloads" };
        guide.Click += async (_, _) => await Presenter.DependencyGuide.ShowAsync(_shell, null);
        docs.Children.Add(guide);

        // ---- Screenshots ----
        var cap = Section(body, "Screen capture");
        var dest = new RadioButtons { Header = "Put screenshots in", Items = { "A new note", "The note that's open" }, SelectedIndex = (int)_p.ScreenshotDestination };
        dest.SelectionChanged += (_, _) => { _p.ScreenshotDestination = (ScreenshotDestination)dest.SelectedIndex; Changed(); };
        cap.Children.Add(dest);
        var layout = new RadioButtons { Header = "Screenshot layout", Items = { "Fit on an A4 page", "Page shaped like the screenshot (best for widescreen content)" }, SelectedIndex = (int)_p.ScreenshotLayout };
        layout.SelectionChanged += (_, _) => { _p.ScreenshotLayout = (ScreenshotLayout)layout.SelectedIndex; Changed(); };
        cap.Children.Add(layout);
        var mode = new ComboBox { Header = "Single-click capture takes", Items = { "The display I'm using", "The active window", "A region I select", "All displays" }, SelectedIndex = (int)_p.DefaultCaptureMode };
        mode.SelectionChanged += (_, _) => { _p.DefaultCaptureMode = (CaptureMode)mode.SelectedIndex; Changed(); };
        cap.Children.Add(mode);
        var hotkey = new TextBox { Header = "Keyboard shortcut", Text = _p.CaptureHotkey, MaxWidth = 240, HorizontalAlignment = HorizontalAlignment.Left };
        hotkey.LostFocus += (_, _) => { _p.CaptureHotkey = hotkey.Text.Trim(); Changed("The new shortcut takes effect when NativeWrite Capture restarts."); };
        cap.Children.Add(hotkey);
        var autostart = new ToggleSwitch { Header = "Start NativeWrite Capture with Windows (tray icon)", IsOn = _p.StartCaptureWithWindows };
        autostart.Toggled += (_, _) => { _p.StartCaptureWithWindows = autostart.IsOn; ShellIntegration.SetCaptureAutostart(autostart.IsOn); Changed(); };
        cap.Children.Add(autostart);
        var floating = new ToggleSwitch
        {
            Header = "Floating capture button — stays on top of everything, even full-screen PowerPoint slide shows",
            IsOn = NativeWrite.Ipc.CaptureButtonState.Load().Visible,
        };
        floating.Toggled += (_, _) => ShellIntegration.SetFloatingCaptureButton(floating.IsOn);
        cap.Children.Add(floating);
        cap.Children.Add(Note("Tap the button to capture the screen (the button never appears in the screenshot). Drag it anywhere; right-click or press and hold with the pen for more options."));
        // ---- Screenshot muncher ----
        var munch = new ToggleSwitch { Header = "Screenshot muncher — a little monster chomps the screen when you take a screenshot", IsOn = _p.MunchAnimation };
        var munchSound = new ToggleSwitch { Header = "Munch sound", IsOn = _p.MunchSound };
        var munchColors = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var swatches = new List<(ColorSwatch Swatch, NativeWrite.Core.Capture.MunchColor Color)>();
        foreach (var mc in Enum.GetValues<NativeWrite.Core.Capture.MunchColor>())
        {
            var col = NativeWrite.Core.Capture.Munch.Palette(mc).Body;
            var sw = new ColorSwatch(col.ToColor(), $"{mc} monster", 40) { IsSelected = _p.MunchColor == mc };
            var c = mc;
            sw.Click += (_, _) =>
            {
                _p.MunchColor = c;
                foreach (var (s2, c2) in swatches) s2.IsSelected = c2 == c;
                Changed();
            };
            swatches.Add((sw, mc));
            munchColors.Children.Add(sw);
        }
        var preview = new Button { Content = "Preview" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(preview, "Preview the screenshot muncher");
        preview.Click += (_, _) => { _shell.SavePreferences(); ShellIntegration.PreviewMuncher(); };
        munchColors.Children.Add(preview);
        void MunchEnabled() { munchSound.IsEnabled = munch.IsOn; munchColors.Opacity = munch.IsOn ? 1 : 0.5; }
        munch.Toggled += (_, _) => { _p.MunchAnimation = munch.IsOn; MunchEnabled(); Changed(); };
        munchSound.Toggled += (_, _) => { _p.MunchSound = munchSound.IsOn; Changed(); };
        MunchEnabled();
        cap.Children.Add(munch);
        cap.Children.Add(Theme.Text("Monster colour", 14));
        cap.Children.Add(munchColors);
        cap.Children.Add(munchSound);
        cap.Children.Add(Note("The monster appears after the screenshot is taken, so it's never in your screenshot. It's skipped when Windows animations are turned off."));
        cap.Children.Add(Note("Tip: pin \"NativeWrite Capture\" from the Start menu to your taskbar — one click captures your screen and opens it ready to write on. Captures stay on this computer."));

        // ---- Accessibility & performance ----
        var a11y = Section(body, "Accessibility and performance");
        var motion = new ComboBox { Header = "Animations", Items = { "Follow Windows setting", "Reduce motion", "Full animations" }, SelectedIndex = _p.ReduceMotion is null ? 0 : _p.ReduceMotion.Value ? 1 : 2 };
        motion.SelectionChanged += (_, _) =>
        {
            _p.ReduceMotion = motion.SelectedIndex switch { 1 => true, 2 => false, _ => null };
            Theme.ReduceMotion = _p.ReduceMotion ?? !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
            Changed();
        };
        a11y.Children.Add(motion);
        var perf = new ToggleSwitch { Header = "Show performance overlay in notes (Ctrl+Shift+F12)", IsOn = _p.ShowPerformanceOverlay };
        perf.Toggled += (_, _) => { _p.ShowPerformanceOverlay = perf.IsOn; Changed(); };
        a11y.Children.Add(perf);

        // ---- About ----
        var about = Section(body, "About");
        var updates = new ToggleSwitch { Header = "Check for updates when NativeWrite opens", IsOn = _p.CheckForUpdates };
        updates.Toggled += (_, _) => { _p.CheckForUpdates = updates.IsOn; Changed(); };
        about.Children.Add(updates);
        var checkNow = new Button { Content = "Check for updates now" };
        checkNow.Click += async (_, _) => { checkNow.IsEnabled = false; try { await Updater.CheckNowAsync(_shell); } finally { checkNow.IsEnabled = true; } };
        about.Children.Add(checkNow);
        about.Children.Add(Note("Updates come from NativeWrite's GitHub releases. You're always asked first; your notes are saved before installing, and the download is checked against GitHub's published checksum."));
        about.Children.Add(Note($"NativeWrite {NoteFile.AppVersion} · {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture} · note format v{NoteFile.FormatVersion}"));
        about.Children.Add(Note($"Device settings and logs: {AppPaths.AppData}"));

        SetRow(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } is var sv ? sv : sv, 1);
        Children.Add(sv);
    }

    private readonly VariableSizedWrapGrid _templateGrid = new() { Orientation = Orientation.Horizontal, ItemWidth = 104, ItemHeight = 150 };
    private readonly List<ColorSwatch> _paperSwatches = new();

    /// <summary>Default page layout, template and paper colour for every new note.</summary>
    private void BuildNewNoteDefaults(StackPanel card)
    {
        card.Children.Add(Note("Every new note starts with these. You can still change any note from its Page settings."));

        var orientation = new RadioButtons { Header = "Page orientation", MaxColumns = 2, Items = { "Portrait", "Landscape" }, SelectedIndex = (int)_p.DefaultPageSettings.Orientation };
        orientation.SelectionChanged += (_, _) => SetDefaults(s => s with { Orientation = (NativeWrite.Core.Document.PageOrientation)Math.Max(0, orientation.SelectedIndex) });
        card.Children.Add(orientation);

        var mode = new RadioButtons { Header = "Pages", MaxColumns = 2, Items = { "Individual pages", "One infinite page" }, SelectedIndex = (int)_p.DefaultPageSettings.Mode };
        var scroll = new ComboBox { Header = "Scrolling direction", Items = { "Vertical", "Horizontal", "2-page horizontal" }, SelectedIndex = (int)_p.DefaultPageSettings.Scroll, MinWidth = 220 };
        mode.SelectionChanged += (_, _) =>
        {
            var m = (NativeWrite.Core.Document.PageMode)Math.Max(0, mode.SelectedIndex);
            SetDefaults(s => s with { Mode = m, Scroll = m == NativeWrite.Core.Document.PageMode.Infinite ? NativeWrite.Core.Document.ScrollDirection.Vertical : s.Scroll });
            if (m == NativeWrite.Core.Document.PageMode.Infinite) scroll.SelectedIndex = 0;
        };
        scroll.SelectionChanged += (_, _) =>
        {
            var d = (NativeWrite.Core.Document.ScrollDirection)Math.Max(0, scroll.SelectedIndex);
            SetDefaults(s => s with { Scroll = d, Mode = d == NativeWrite.Core.Document.ScrollDirection.Vertical ? s.Mode : NativeWrite.Core.Document.PageMode.IndividualPages });
            if (d != NativeWrite.Core.Document.ScrollDirection.Vertical) mode.SelectedIndex = 0;
        };
        card.Children.Add(mode);
        card.Children.Add(scroll);

        card.Children.Add(Theme.Text("Paper colour", 14));
        var swatches = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 44, ItemHeight = 44 };
        foreach (var (name, color) in NativeWrite.Core.Document.PaperColors.Swatches)
        {
            var sw = new ColorSwatch(color.ToColor(), name, 40);
            var c = color;
            sw.Click += (_, _) => { SetDefaults(s => s with { Background = c }); RefreshPaper(); };
            _paperSwatches.Add(sw);
            swatches.Children.Add(sw);
        }
        var custom = new ToolButton(Glyphs.Add, "Custom paper colour", 40, 14);
        custom.Click += (_, _) =>
        {
            var picker = new ColorPicker { Color = _p.DefaultPageSettings.Background.ToColor(), IsAlphaEnabled = false };
            var fly = new Flyout { Content = picker };
            fly.Closed += (_, _) => { SetDefaults(s => s with { Background = picker.Color.ToArgb() }); RefreshPaper(); };
            fly.ShowAt(custom);
        };
        swatches.Children.Add(custom);
        card.Children.Add(swatches);

        card.Children.Add(Theme.Text("Page template", 14));
        card.Children.Add(_templateGrid);
        RefreshPaper();
    }

    private void SetDefaults(Func<NativeWrite.Core.Document.PageSettings, NativeWrite.Core.Document.PageSettings> change)
    {
        var next = change(_p.DefaultPageSettings) with { AutoAddPages = true };
        if (next == _p.DefaultPageSettings) return;
        _p.DefaultPageSettings = next;
        Changed();
    }

    /// <summary>Re-renders the template choices on the chosen paper colour and marks the selection.</summary>
    private void RefreshPaper()
    {
        var d = _p.DefaultPageSettings;
        foreach (var sw in _paperSwatches) sw.IsSelected = sw.Color.ToArgb().Value == d.Background.Value;
        _templateGrid.Children.Clear();
        foreach (var t in NativeWrite.Core.Templates.TemplateRegistry.All.Where(t => t.Category != NativeWrite.Core.Templates.TemplateCategory.Covers))
        {
            bool selected = t.Id == d.DefaultTemplateId;
            var label = Theme.Text(t.Name, 12, bold: selected);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.MaxWidth = 92;
            var thumb = new Border
            {
                Child = new TemplateThumbnail(t.Id, NativeWrite.Core.Geometry.SizeMm.A4Portrait, d.Background, 72),
                BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8), Padding = new Thickness(2),
                BorderBrush = new SolidColorBrush(selected ? Theme.Accent : Colors.Transparent),
            };
            var b = new Button
            {
                Content = new StackPanel { Spacing = 4, Children = { thumb, label } },
                Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(4),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, $"{t.Name} template{(selected ? ", selected" : "")}");
            ToolTipService.SetToolTip(b, t.Name);
            var id = t.Id;
            b.Click += (_, _) => { SetDefaults(s => s with { DefaultTemplateId = id }); RefreshPaper(); };
            _templateGrid.Children.Add(b);
        }
    }

    private static StackPanel Section(Panel parent, string title)
    {
        var card = new StackPanel { Spacing = 12 };
        var border = new Border { Background = new SolidColorBrush(Theme.Surface), CornerRadius = new CornerRadius(18), Padding = new Thickness(20), Child = card };
        card.Children.Add(Theme.Text(title, 16, bold: true));
        parent.Children.Add(border);
        return card;
    }

    private static TextBlock Note(string text)
    {
        var t = Theme.Text(text, 13, color: Theme.TextSecondary);
        t.TextWrapping = TextWrapping.Wrap;
        return t;
    }

    private void Changed(string? info = null)
    {
        _shell.SavePreferences();
    }

    private async Task MoveLibraryAsync()
    {
        var target = await Pickers.PickFolderAsync(_shell.Hwnd);
        if (target is null) return;
        var newRoot = Path.Combine(target, "NativeWrite");
        var progress = new ProgressBar { Minimum = 0, Maximum = 1, Width = 320 };
        var dialog = new ContentDialog
        {
            Title = "Moving your notes",
            Content = new StackPanel { Spacing = 12, Children = { Theme.Text($"Copying to {newRoot}…", 14), progress } },
            XamlRoot = XamlRoot,
        };
        await _shell.ShowLibraryAsync(); // closes the open note so every file can be copied
        _ = dialog.ShowAsync();
        try
        {
            var result = await LibraryRelocator.MoveAsync(_shell.Library.Root, newRoot, deleteOriginal: true,
                new Progress<double>(v => progress.Value = v));
            _shell.ChangeLibrary(result.NewRoot);
            _libraryPath.Text = result.NewRoot;
            dialog.Hide();
            await _shell.ShowMessageAsync("Library moved", $"{result.FilesCopied} file(s) moved to {result.NewRoot}.");
        }
        catch (Exception ex)
        {
            dialog.Hide();
            Log.Error("Library move failed", ex);
            await _shell.ShowMessageAsync("Couldn't move the library", ex.Message + "\nYour notes are still in the original folder.");
        }
    }
}
