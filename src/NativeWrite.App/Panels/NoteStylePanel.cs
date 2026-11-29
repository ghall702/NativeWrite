using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NativeWrite.App.Controls;
using NativeWrite.App.Editor;
using NativeWrite.Core.Document;
using NativeWrite.Core.Profiles;
using NativeWrite.Core.Templates;

namespace NativeWrite.App.Panels;

/// <summary>
/// "Note style": add a cover, preview the current page, browse templates by category,
/// then apply to this page, all pages or new pages. Content is never modified.
/// </summary>
public sealed class NoteStylePanel : FloatingPanel
{
    private static readonly (string Label, TemplateCategory Cat)[] Categories =
    {
        ("Basic", TemplateCategory.Basic), ("Academic", TemplateCategory.Academic),
        ("Planners", TemplateCategory.Planners), ("Journals", TemplateCategory.Journals), ("Covers", TemplateCategory.Covers),
    };

    private readonly EditorView _view;
    private readonly VariableSizedWrapGrid _grid;
    private readonly TemplateThumbnail _pagePreview;
    private readonly List<(string Id, TemplateThumbnail Thumb)> _thumbs = new();
    private readonly PillTabs _tabs;
    private readonly PillTabs _scope;
    private string _selected;
    private readonly double _thumbWidth;

    public NoteStylePanel(EditorView view)
        : base("Note style", Math.Max(460, DeviceProfile.For(view.Prefs.Profile).PanelWidth * 1.45), DeviceProfile.For(view.Prefs.Profile).PanelTextSize)
    {
        _view = view;
        var doc = view.Controller.Doc;
        var page = doc.Pages[view.Controller.CurrentPageIndex];
        _selected = page.TemplateId;
        double text = DeviceProfile.For(view.Prefs.Profile).PanelTextSize;
        _thumbWidth = (Width - 40 - 3 * 16) / 3;

        var body = new StackPanel { Spacing = 14 };

        // Cover + page cards.
        var cards = new Grid { ColumnSpacing = 14, Height = 170 };
        cards.ColumnDefinitions.Add(new ColumnDefinition());
        cards.ColumnDefinitions.Add(new ColumnDefinition());
        var addCover = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            Background = new SolidColorBrush(Theme.Workspace), CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(0),
        };
        var coverContent = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        coverContent.Children.Add(new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(22), Background = new SolidColorBrush(Theme.Selected), Child = Theme.Glyph(Glyphs.Add, 18) });
        coverContent.Children.Add(Theme.Text("Add cover", text));
        addCover.Content = coverContent;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(addCover, "Add cover");
        addCover.Click += (_, _) => _tabs!.Select(4);
        cards.Children.Add(addCover);

        _pagePreview = new TemplateThumbnail(_selected, page.Size, page.BackgroundOverride ?? doc.Settings.Background, 86);
        var pageCard = new Border
        {
            Background = new SolidColorBrush(Theme.Workspace), CornerRadius = new CornerRadius(18), Padding = new Thickness(10),
            Child = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { _pagePreview, Theme.Text("Page", text, bold: true) } },
        };
        ((TextBlock)((StackPanel)pageCard.Child).Children[1]).HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetColumn(pageCard, 1);
        cards.Children.Add(pageCard);
        body.Children.Add(cards);

        _tabs = new PillTabs(Categories.Select(c => c.Label), text);
        _tabs.SelectionChanged += _ => Populate();
        body.Children.Add(new ScrollViewer { Content = _tabs, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Auto, VerticalScrollMode = ScrollMode.Disabled });

        _grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = _thumbWidth + 16, MaximumRowsOrColumns = 3 };
        body.Children.Add(new ScrollViewer { Content = _grid, MaxHeight = 330, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        _scope = new PillTabs(new[] { "This page", "All pages", "New pages" }, text - 1);
        body.Children.Add(_scope);

        var apply = new Button
        {
            Content = Theme.Text("Apply", text + 1, bold: true, color: Colors.White), HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Theme.Accent), CornerRadius = new CornerRadius(22), Padding = new Thickness(0, 10, 0, 10),
        };
        apply.Click += (_, _) => Apply();
        body.Children.Add(apply);
        Body = body;

        var cat = TemplateRegistry.Get(_selected).Category;
        _tabs.Select(Array.FindIndex(Categories, c => c.Cat == cat) is var i and >= 0 ? i : 0, raise: false);
        Populate();
    }

    private void Populate()
    {
        _grid.Children.Clear();
        _thumbs.Clear();
        var doc = _view.Controller.Doc;
        var page = doc.Pages[_view.Controller.CurrentPageIndex];
        var cat = Categories[_tabs.SelectedIndex].Cat;
        foreach (var t in TemplateRegistry.InCategory(cat))
        {
            var thumb = new TemplateThumbnail(t.Id, page.Size, page.BackgroundOverride ?? doc.Settings.Background, _thumbWidth) { IsSelected = t.Id == _selected };
            var label = Theme.Text(t.Name, 12, color: Theme.TextSecondary);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var stack = new StackPanel { Spacing = 6, Children = { thumb, label } };
            var b = new Button { Content = stack, Padding = new Thickness(4), Margin = new Thickness(4, 4, 4, 10), Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, t.Name);
            string id = t.Id;
            b.Click += (_, _) => Select(id);
            b.DoubleTapped += (_, _) => { Select(id); Apply(); };
            _thumbs.Add((t.Id, thumb));
            _grid.Children.Add(b);
        }
    }

    private void Select(string id)
    {
        _selected = id;
        foreach (var (tid, thumb) in _thumbs) thumb.IsSelected = tid == id;
        var doc = _view.Controller.Doc;
        var page = doc.Pages[_view.Controller.CurrentPageIndex];
        _pagePreview.Update(id, page.Size, page.BackgroundOverride ?? doc.Settings.Background);
    }

    private void Apply()
    {
        var c = _view.Controller;
        var doc = c.Doc;
        var t = TemplateRegistry.Get(_selected);
        if (t.IsCover)
        {
            // Covers become (or replace) the first page; existing pages are untouched.
            var first = doc.Pages[0];
            if (TemplateRegistry.Get(first.TemplateId).IsCover)
                c.Undo.Execute(new SetTemplateCommand(doc, new[] { first }, t.Id, alsoForNewPages: false));
            else
            {
                var cover = doc.CreateBlankPage();
                c.Undo.Execute(new CompositeCommand("Add cover", new IDocumentCommand[] { new InsertPageCommand(0, cover), new SetTemplateCommand(doc, new[] { cover }, t.Id, false) }));
            }
            c.GoToPage(0);
        }
        else
        {
            var pages = _scope.SelectedIndex switch
            {
                0 => new NativeWrite.Core.Document.Page[] { doc.Pages[c.CurrentPageIndex] },
                1 => doc.Pages.Where(p => !TemplateRegistry.Get(p.TemplateId).IsCover).ToArray(),
                _ => Array.Empty<NativeWrite.Core.Document.Page>(),
            };
            c.Undo.Execute(new SetTemplateCommand(doc, pages, t.Id, alsoForNewPages: _scope.SelectedIndex != 0));
        }
        Hide();
    }
}
