using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using NativeWrite.App.Controls;
using NativeWrite.App.Services;
using NativeWrite.App.Shell;
using NativeWrite.Core.Document;
using NativeWrite.Storage;

namespace NativeWrite.App.Library;

/// <summary>Note library: sidebar (all notes, recent, folders, trash) and a grid of note cards.</summary>
public sealed class LibraryView : Grid
{
    private enum Scope { All, Recent, Documents, Folder, Trash }
    private enum DocFilter { All, Notebooks, Presentations, Pdfs }
    private DocFilter _docFilter = DocFilter.All;
    private readonly StackPanel _filters = new() { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(32, 0, 24, 12) };

    private readonly MainWindow _shell;
    private readonly StackPanel _sidebarItems = new() { Spacing = 2 };
    private readonly VariableSizedWrapGrid _grid = new() { Orientation = Orientation.Horizontal, ItemWidth = 184, ItemHeight = 276 };
    private readonly TextBlock _heading;
    private readonly TextBlock _empty;
    private readonly TextBox _search;
    private readonly Border _drag = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private Scope _scope = Scope.All;
    private string? _folder;
    private CancellationTokenSource? _loadCts;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _refreshTimer;

    public LibraryView(MainWindow shell)
    {
        _shell = shell;
        Background = new SolidColorBrush(Theme.Surface);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(268) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // ---- Sidebar ----
        var sidebar = new Grid { Background = new SolidColorBrush(Theme.Workspace), Padding = new Thickness(12, 12, 12, 12) };
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(8, 6, 0, 18) };
        brand.Children.Add(new Image { Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "NativeWrite.png"))), Width = 26, Height = 26 });
        brand.Children.Add(Theme.Text("NativeWrite", 17, bold: true));
        sidebar.Children.Add(brand);
        var scroller = new ScrollViewer { Content = _sidebarItems, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        SetRow(scroller, 1);
        sidebar.Children.Add(scroller);
        var settings = SidebarButton(Glyphs.Settings, "Settings", null, false, () => _shell.ShowSettings());
        SetRow(settings, 2);
        sidebar.Children.Add(settings);
        Children.Add(sidebar);

        // ---- Main ----
        var main = new Grid();
        SetColumn(main, 1);
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var titleBar = new Grid { Height = 48 };
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(shell.CaptionButtonsWidth) });
        titleBar.Children.Add(_drag);
        main.Children.Add(titleBar);

        var header = new Grid { Padding = new Thickness(32, 0, 24, 12), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _heading = Theme.Text("All notes", 24, bold: true);
        header.Children.Add(_heading);
        _search = new TextBox { PlaceholderText = "Search notes", Width = 260, CornerRadius = new CornerRadius(18), Padding = new Thickness(14, 7, 14, 7), VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_search, "Search notes by title");
        _search.TextChanged += (_, _) => Reload();
        SetColumn(_search, 1);
        header.Children.Add(_search);
        var quick = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var newDeck = new ToolButton("\uE7F4", "New presentation", 38, 16);
        newDeck.Click += async (_, _) => await _shell.OpenPresentationAsync(null);
        var open = new ToolButton("\uE8E5", "Open a PDF or presentation (Ctrl+O)", 38, 16);
        open.Click += async (_, _) => await OpenFileAsync();
        quick.Children.Add(newDeck); quick.Children.Add(open);
        SetColumn(quick, 2);
        header.Children.Add(quick);
        var more = new ToolButton(Glyphs.More, "More", 38, 16);
        more.Click += (_, _) => ShowMoreMenu(more);
        SetColumn(more, 3);
        header.Children.Add(more);
        var headerStack = new StackPanel { Children = { header, _filters } };
        SetRow(headerStack, 1);
        main.Children.Add(headerStack);
        foreach (var (f, label) in new[] { (DocFilter.All, "All"), (DocFilter.Notebooks, "Notebooks"), (DocFilter.Presentations, "Presentations"), (DocFilter.Pdfs, "PDFs") })
        {
            var chip = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Content = label, CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 5, 14, 5), IsChecked = f == _docFilter, Tag = f };
            chip.Click += (_, _) =>
            {
                _docFilter = f;
                foreach (var c in _filters.Children.OfType<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>()) c.IsChecked = (DocFilter)c.Tag == f;
                Reload();
            };
            _filters.Children.Add(chip);
        }
        _filters.Visibility = Visibility.Collapsed;

        var content = new Grid();
        _empty = Theme.Text("No notes yet — tap the pen button to start writing.", 15, color: Theme.TextSecondary);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.Visibility = Visibility.Collapsed;
        content.Children.Add(new ScrollViewer { Content = _grid, Padding = new Thickness(24, 0, 24, 96), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        content.Children.Add(_empty);
        var fab = new Button
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(32), Background = new SolidColorBrush(Theme.Accent),
            Content = Theme.Glyph(Glyphs.Pen, 22, Colors.White), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 32, 32), Shadow = new ThemeShadow(), Translation = new Vector3(0, 0, 24),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(fab, "New note");
        ToolTipService.SetToolTip(fab, "New note (Ctrl+N)");
        fab.Click += async (_, _) => await _shell.CreateNoteAsync(_scope == Scope.Folder ? _folder : null);
        content.Children.Add(fab);
        SetRow(content, 2);
        main.Children.Add(content);
        Children.Add(main);

        var newNote = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.N, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        newNote.Invoked += async (_, e) => { e.Handled = true; await _shell.CreateNoteAsync(_scope == Scope.Folder ? _folder : null); };
        KeyboardAccelerators.Add(newNote);
        KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        var openKey = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.O, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        openKey.Invoked += async (_, e) => { e.Handled = true; await OpenFileAsync(); };
        KeyboardAccelerators.Add(openKey);

        _refreshTimer = DispatcherQueue.CreateTimer();
        _refreshTimer.Interval = TimeSpan.FromMilliseconds(400);
        _refreshTimer.IsRepeating = false;
        _refreshTimer.Tick += (_, _) => { BuildSidebar(); Reload(); };
        _shell.Library.ExternallyChanged += OnExternalChange;
        Unloaded += (_, _) => _shell.Library.ExternallyChanged -= OnExternalChange;
        Loaded += (_, _) => _shell.SetTitleBarDragRegion(_drag);

        BuildSidebar();
        Reload();
    }

    private void OnExternalChange() => DispatcherQueue.TryEnqueue(() => { _refreshTimer.Stop(); _refreshTimer.Start(); });

    private Button SidebarButton(string glyph, string text, int? count, bool selected, Action click, int depth = 0)
    {
        var g = new Grid { ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Theme.Glyph(glyph, 15, selected ? Theme.Accent : Theme.TextPrimary));
        var t = Theme.Text(text, 14, bold: selected);
        SetColumn(t, 1); g.Children.Add(t);
        if (count is int c) { var ct = Theme.Text(c.ToString(), 12, color: Theme.TextSecondary); SetColumn(ct, 2); g.Children.Add(ct); }
        var b = new Button
        {
            Content = g, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(selected ? Theme.Selected : Colors.Transparent), BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(12 + depth * 16, 9, 12, 9),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, text);
        b.Click += (_, _) => click();
        return b;
    }

    private void BuildSidebar()
    {
        _sidebarItems.Children.Clear();
        _sidebarItems.Children.Add(SidebarButton(Glyphs.Notes, "All notes", null, _scope == Scope.All, () => SetScope(Scope.All, null)));
        _sidebarItems.Children.Add(SidebarButton(Glyphs.Recent, "Recent", null, _scope == Scope.Recent, () => SetScope(Scope.Recent, null)));
        _sidebarItems.Children.Add(SidebarButton("\uE8A5", "Documents", null, _scope == Scope.Documents, () => SetScope(Scope.Documents, null)));

        var folderHeader = new Grid { Margin = new Thickness(12, 18, 0, 4) };
        folderHeader.Children.Add(Theme.Text("Folders", 12, color: Theme.TextSecondary));
        var add = new ToolButton(Glyphs.NewFolder, "New folder", 30, 13) { HorizontalAlignment = HorizontalAlignment.Right };
        add.Click += async (_, _) =>
        {
            var name = await Prompt("New folder", "Folder name", "");
            if (!string.IsNullOrWhiteSpace(name)) { _shell.Library.CreateFolder(_scope == Scope.Folder ? _folder : null, name); BuildSidebar(); }
        };
        folderHeader.Children.Add(add);
        _sidebarItems.Children.Add(folderHeader);

        foreach (var f in _shell.Library.GetFolders())
        {
            var path = f.Path;
            var b = SidebarButton(Glyphs.Folder, f.Name, null, _scope == Scope.Folder && string.Equals(_folder, path, StringComparison.OrdinalIgnoreCase), () => SetScope(Scope.Folder, path), f.Depth);
            var m = new MenuFlyout();
            Editor.EditorView.Add(m, "Rename", Glyphs.Rename, async () =>
            {
                var n = await Prompt("Rename folder", "Folder name", f.Name);
                if (!string.IsNullOrWhiteSpace(n)) { var np = _shell.Library.RenameFolder(path, n); if (_folder == path) _folder = np; BuildSidebar(); Reload(); }
            });
            Editor.EditorView.Add(m, "New subfolder", Glyphs.NewFolder, async () =>
            {
                var n = await Prompt("New folder", "Folder name", "");
                if (!string.IsNullOrWhiteSpace(n)) { _shell.Library.CreateFolder(path, n); BuildSidebar(); }
            });
            Editor.EditorView.Add(m, "Show in File Explorer", Glyphs.Folder, () => Platform.ShellIntegration.RevealInExplorer(path));
            Editor.EditorView.Add(m, "Delete folder", Glyphs.Delete, () => { _shell.Library.DeleteFolder(path); SetScope(Scope.All, null); });
            b.ContextFlyout = m;
            b.AllowDrop = true;
            b.DragOver += (_, e) => e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
            b.Drop += async (_, e) =>
            {
                if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
                {
                    var note = await e.DataView.GetTextAsync();
                    if (File.Exists(note)) { _shell.Library.MoveNote(note, path); Reload(); }
                }
            };
            _sidebarItems.Children.Add(b);
        }

        _sidebarItems.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Theme.Divider), Margin = new Thickness(8, 14, 8, 8) });
        _sidebarItems.Children.Add(SidebarButton(Glyphs.Delete, "Trash", null, _scope == Scope.Trash, () => SetScope(Scope.Trash, null)));
    }

    private void SetScope(Scope scope, string? folder)
    {
        _scope = scope;
        _folder = folder;
        _heading.Text = scope switch
        {
            Scope.Recent => "Recent",
            Scope.Trash => "Trash",
            Scope.Documents => "Recent documents",
            Scope.Folder => Path.GetFileName(folder) ?? "Folder",
            _ => "All notes",
        };
        _filters.Visibility = scope == Scope.Documents ? Visibility.Visible : Visibility.Collapsed;
        BuildSidebar();
        Reload();
    }

    private async Task OpenFileAsync()
    {
        var path = await Pickers.PickDocumentAsync(_shell.Hwnd);
        if (path is not null) await _shell.OpenDocumentAsync(path);
    }

    /// <summary>Recently opened notebooks, PDFs and presentations (any folder), filtered by kind.</summary>
    private void ShowDocuments(string search)
    {
        _grid.Children.Clear();
        var kind = _docFilter switch { DocFilter.Notebooks => DocumentKind.Notebook, DocFilter.Presentations => DocumentKind.Presentation, DocFilter.Pdfs => DocumentKind.Pdf, _ => DocumentKind.Unknown };
        var docs = _shell.Prefs.RecentDocuments
            .Where(d => kind == DocumentKind.Unknown || d.Kind == kind)
            .Where(d => string.IsNullOrEmpty(search) || Path.GetFileName(d.Path).Contains(search, StringComparison.OrdinalIgnoreCase))
            .ToList();
        _empty.Text = "Documents you open appear here. Tap the open button to open a PDF or presentation.";
        _empty.Visibility = docs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var d in docs) _grid.Children.Add(DocumentCard(d));
    }

    private UIElement DocumentCard(NativeWrite.Core.Settings.RecentDocument d)
    {
        bool exists = File.Exists(d.Path);
        var (glyph, label) = d.Kind switch
        {
            DocumentKind.Pdf => ("\uEA90", "PDF"),
            DocumentKind.Presentation => ("\uE7F4", "Presentation"),
            _ => (Glyphs.Notes, "Notebook"),
        };
        var face = new Grid { Width = 150, Height = 206 };
        face.Children.Add(new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 8,
            Children = { Theme.Glyph(glyph, 40, Theme.Accent), Theme.Text(label, 12, color: Theme.TextSecondary) },
        });
        var thumb = new Border { CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Colors.White), BorderBrush = new SolidColorBrush(Theme.Divider), BorderThickness = new Thickness(1), Child = face, Opacity = exists ? 1 : 0.45 };
        var title = Theme.Text(Path.GetFileNameWithoutExtension(d.Path), 14, bold: true);
        title.HorizontalAlignment = HorizontalAlignment.Center; title.MaxWidth = 160; title.TextTrimming = TextTrimming.CharacterEllipsis;
        var date = Theme.Text(exists ? d.OpenedUtc.ToLocalTime().ToString("d MMM yyyy") : "Missing", 12, color: Theme.TextSecondary);
        date.HorizontalAlignment = HorizontalAlignment.Center;
        var b = new Button { Content = new StackPanel { Spacing = 6, Children = { thumb, title, date } }, Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(8), Margin = new Thickness(4) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, $"{title.Text}, {label}, opened {date.Text}");
        ToolTipService.SetToolTip(b, d.Path);
        b.Click += async (_, _) =>
        {
            if (File.Exists(d.Path)) await _shell.OpenDocumentAsync(d.Path);
            else await _shell.ShowMessageAsync("File not found", $"{d.Path} was moved or deleted.");
        };
        var m = new MenuFlyout();
        Editor.EditorView.Add(m, "Open in new window", Glyphs.Pen, () => _ = AppServices.OpenInNewWindowAsync(d.Path));
        Editor.EditorView.Add(m, "Show in File Explorer", Glyphs.Folder, () => Platform.ShellIntegration.RevealInExplorer(d.Path));
        Editor.EditorView.Add(m, "Remove from list", Glyphs.Delete, () =>
        {
            _shell.Prefs.RecentDocuments.RemoveAll(r => string.Equals(r.Path, d.Path, StringComparison.OrdinalIgnoreCase));
            _shell.SavePreferences();
            Reload();
        });
        b.ContextFlyout = m;
        return b;
    }

    private async void Reload()
    {
        if (_scope == Scope.Documents) { _loadCts?.Cancel(); ShowDocuments(_search.Text); return; }
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var scope = _scope; var folder = _folder; var search = _search.Text;
        IReadOnlyList<NoteEntry> notes;
        try
        {
            notes = await Task.Run(() => scope switch
            {
                Scope.Trash => _shell.Library.GetTrash(),
                Scope.Folder => _shell.Library.GetNotes(folder, recursive: false, search),
                Scope.Recent => _shell.Library.GetNotes(null, true, search).Take(24).ToList(),
                _ => _shell.Library.GetNotes(null, true, search),
            }, cts.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { Log.Error("Library load failed", ex); notes = Array.Empty<NoteEntry>(); }
        if (cts.IsCancellationRequested) return;

        _grid.Children.Clear();
        _empty.Visibility = notes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _empty.Text = scope == Scope.Trash ? "Trash is empty." : string.IsNullOrEmpty(search) ? "No notes yet — tap the pen button to start writing." : "No notes match your search.";
        foreach (var n in notes) _grid.Children.Add(Card(n, scope == Scope.Trash));
    }

    private UIElement Card(NoteEntry note, bool inTrash)
    {
        var img = new Image { Stretch = Stretch.UniformToFill };
        var thumb = new Border
        {
            Width = 150, Height = 206, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Colors.White),
            BorderBrush = new SolidColorBrush(Theme.Divider), BorderThickness = new Thickness(1), Child = img,
        };
        _ = LoadThumbAsync(note.Path, img);
        var title = Theme.Text(note.Title, 14, bold: true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.MaxWidth = 160;
        var date = Theme.Text(note.ModifiedUtc.ToLocalTime().ToString("d MMM yyyy"), 12, color: Theme.TextSecondary);
        date.HorizontalAlignment = HorizontalAlignment.Center;
        var stack = new StackPanel { Spacing = 6, Children = { thumb, title, date } };
        var b = new Button { Content = stack, Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(8), Margin = new Thickness(4) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, $"{note.Title}, edited {date.Text}");
        ToolTipService.SetToolTip(b, $"{note.Title}\nCreated {note.CreatedUtc.ToLocalTime():g}\nEdited {note.ModifiedUtc.ToLocalTime():g}\n{note.PageCount} page(s)");

        var m = new MenuFlyout();
        if (inTrash)
        {
            Editor.EditorView.Add(m, "Restore", Glyphs.Undo, () => { _shell.Library.RestoreNote(note.Path); Reload(); });
            Editor.EditorView.Add(m, "Empty trash", Glyphs.Delete, async () =>
            {
                if (await Confirm("Empty trash?", "Notes in the trash will be permanently deleted.")) { _shell.Library.EmptyTrash(); Reload(); }
            });
        }
        else
        {
            b.Click += async (_, _) => await _shell.OpenNoteAsync(note.Path);
            Editor.EditorView.Add(m, "Open", Glyphs.Pen, async () => await _shell.OpenNoteAsync(note.Path));
            Editor.EditorView.Add(m, "Rename", Glyphs.Rename, async () =>
            {
                var n = await Prompt("Rename note", "Title", note.Title);
                if (!string.IsNullOrWhiteSpace(n)) { _shell.Library.RenameNote(note.Path, n); Reload(); }
            });
            Editor.EditorView.Add(m, "Duplicate", Glyphs.Duplicate, () => { _shell.Library.DuplicateNote(note.Path); Reload(); });
            var move = new MenuFlyoutSubItem { Text = "Move to", Icon = new FontIcon { Glyph = Glyphs.Folder, FontFamily = Theme.Icons } };
            var rootItem = new MenuFlyoutItem { Text = "All notes (top level)" };
            rootItem.Click += (_, _) => { _shell.Library.MoveNote(note.Path, _shell.Library.Root); Reload(); };
            move.Items.Add(rootItem);
            foreach (var f in _shell.Library.GetFolders())
            {
                var item = new MenuFlyoutItem { Text = new string(' ', f.Depth * 3) + f.Name };
                var target = f.Path;
                item.Click += (_, _) => { _shell.Library.MoveNote(note.Path, target); Reload(); };
                move.Items.Add(item);
            }
            m.Items.Add(move);
            Editor.EditorView.Add(m, "Show in File Explorer", Glyphs.Folder, () => Platform.ShellIntegration.RevealInExplorer(note.Path));
            m.Items.Add(new MenuFlyoutSeparator());
            Editor.EditorView.Add(m, "Delete", Glyphs.Delete, () => { _shell.Library.DeleteNote(note.Path); Reload(); });
            b.CanDrag = true;
            b.DragStarting += (_, e) => e.Data.SetText(note.Path);
        }
        b.ContextFlyout = m;
        return b;
    }

    private async Task LoadThumbAsync(string path, Image target)
    {
        var bytes = await Task.Run(() => _shell.Library.GetThumbnail(path));
        if (bytes is null) return;
        var bmp = new BitmapImage { DecodePixelWidth = 300 };
        using var ms = new MemoryStream(bytes);
        await bmp.SetSourceAsync(ms.AsRandomAccessStream());
        target.Source = bmp;
    }

    private void ShowMoreMenu(FrameworkElement anchor)
    {
        var m = new MenuFlyout();
        Editor.EditorView.Add(m, "Open PDF or presentation…", "\uE8E5", async () => await OpenFileAsync());
        Editor.EditorView.Add(m, "New presentation", "\uE7F4", async () => await _shell.OpenPresentationAsync(null));
        Editor.EditorView.Add(m, "Import note (.nwnote)…", Glyphs.Add, async () =>
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add(AppPaths.NoteExtension);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _shell.Hwnd);
            var f = await picker.PickSingleFileAsync();
            if (f is null) return;
            var target = NoteLibrary.UniquePath(_scope == Scope.Folder && _folder is not null ? _folder : _shell.Library.Root, Path.GetFileNameWithoutExtension(f.Path));
            File.Copy(f.Path, target);
            Reload();
        });
        Editor.EditorView.Add(m, "Open library folder", Glyphs.Folder, () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_shell.Library.Root) { UseShellExecute = true }));
        Editor.EditorView.Add(m, "Settings", Glyphs.Settings, _shell.ShowSettings);
        m.ShowAt(anchor);
    }

    private async Task<string?> Prompt(string title, string label, string initial)
    {
        var box = new TextBox { Header = label, Text = initial, SelectionStart = 0, SelectionLength = initial.Length };
        var d = new ContentDialog { Title = title, Content = box, PrimaryButtonText = "OK", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary, XamlRoot = XamlRoot };
        return await d.ShowAsync() == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }

    private async Task<bool> Confirm(string title, string text)
    {
        var d = new ContentDialog { Title = title, Content = text, PrimaryButtonText = "Delete", CloseButtonText = "Cancel", XamlRoot = XamlRoot };
        return await d.ShowAsync() == ContentDialogResult.Primary;
    }
}
