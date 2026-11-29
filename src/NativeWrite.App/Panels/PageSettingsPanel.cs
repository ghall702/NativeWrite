using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using NativeWrite.App.Controls;
using NativeWrite.App.Editor;
using NativeWrite.Core.Document;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Profiles;

namespace NativeWrite.App.Panels;

/// <summary>
/// "Page settings": layout (orientation / individual vs infinite), scrolling direction and
/// paper colour. Changes apply live so the document behind acts as the preview; each change
/// is undoable. Appearance, geometry and navigation are separate settings.
/// </summary>
public sealed class PageSettingsPanel : FloatingPanel
{
    private readonly EditorView _view;
    private readonly List<(Func<PageSettings, bool> IsOn, Border Card)> _layoutCards = new();
    private readonly List<ColorSwatch> _swatches = new();
    private readonly RadioButtons _scroll;

    public PageSettingsPanel(EditorView view)
        : base("Page settings", Math.Max(380, DeviceProfile.For(view.Prefs.Profile).PanelWidth * 1.15), DeviceProfile.For(view.Prefs.Profile).PanelTextSize)
    {
        _view = view;
        double text = DeviceProfile.For(view.Prefs.Profile).PanelTextSize;
        var body = new StackPanel { Spacing = 12 };

        body.Children.Add(Section("Page layout", text));
        var layouts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        layouts.Children.Add(LayoutCard("Portrait", Shape(26, 36), s => s.Orientation == PageOrientation.Portrait, s => s with { Orientation = PageOrientation.Portrait }));
        layouts.Children.Add(LayoutCard("Landscape", Shape(38, 26), s => s.Orientation == PageOrientation.Landscape, s => s with { Orientation = PageOrientation.Landscape }));
        layouts.Children.Add(LayoutCard("Individual pages", Stacked(), s => s.Mode == PageMode.IndividualPages, s => s with { Mode = PageMode.IndividualPages }));
        layouts.Children.Add(LayoutCard("Infinite page", Infinite(), s => s.Mode == PageMode.Infinite, s => s with { Mode = PageMode.Infinite, Scroll = ScrollDirection.Vertical }));
        body.Children.Add(new ScrollViewer { Content = layouts, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Auto, VerticalScrollMode = ScrollMode.Disabled });

        body.Children.Add(Section("Scrolling direction", text));
        _scroll = new RadioButtons();
        _scroll.Items.Add("Vertical");
        _scroll.Items.Add("Horizontal");
        _scroll.Items.Add("2-page horizontal");
        _scroll.SelectedIndex = (int)view.Controller.Doc.Settings.Scroll;
        _scroll.SelectionChanged += (_, _) =>
        {
            if (_scroll.SelectedIndex < 0) return;
            Change(s => s with { Scroll = (ScrollDirection)_scroll.SelectedIndex, Mode = _scroll.SelectedIndex == 0 ? s.Mode : PageMode.IndividualPages });
        };
        body.Children.Add(_scroll);

        body.Children.Add(Section("Background colour", text));
        var swatches = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 42, ItemHeight = 42, MaximumRowsOrColumns = 9 };
        foreach (var (name, color) in PaperColors.Swatches)
        {
            var sw = new ColorSwatch(color.ToColor(), name, 40);
            var c = color;
            sw.Click += (_, _) => Change(s => s with { Background = c });
            _swatches.Add(sw);
            swatches.Children.Add(sw);
        }
        var custom = new ToolButton(Glyphs.Add, "Custom colour", 40, 14);
        custom.Click += (_, _) =>
        {
            var picker = new ColorPicker { Color = view.Controller.Doc.Settings.Background.ToColor(), IsAlphaEnabled = false };
            var fly = new Flyout { Content = picker };
            fly.Closed += (_, _) => Change(s => s with { Background = picker.Color.ToArgb() });
            fly.ShowAt(custom);
        };
        swatches.Children.Add(custom);
        body.Children.Add(swatches);

        var save = new Button { Content = "Use these settings for new notes", HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(18) };
        save.Click += (_, _) =>
        {
            view.Prefs.DefaultPageSettings = view.Controller.Doc.Settings;
            view.SavePreferences();
            save.Content = "Saved as default ✓";
        };
        body.Children.Add(save);
        Body = body;
        Refresh();
    }

    private static TextBlock Section(string s, double text) => Theme.Text(s, text - 1, color: Theme.TextSecondary);

    private void Change(Func<PageSettings, PageSettings> f)
    {
        var c = _view.Controller;
        var next = f(c.Doc.Settings);
        if (next == c.Doc.Settings) return;
        c.Undo.Execute(new ChangeSettingsCommand(c.Doc, next));
        c.FitWidth();
        Refresh();
    }

    private void Refresh()
    {
        var s = _view.Controller.Doc.Settings;
        foreach (var (isOn, card) in _layoutCards)
        {
            bool on = isOn(s);
            card.Background = new SolidColorBrush(on ? Theme.AccentSoft : Theme.Workspace);
            card.BorderBrush = new SolidColorBrush(on ? Theme.Accent : Colors.Transparent);
        }
        foreach (var sw in _swatches) sw.IsSelected = sw.Color.ToArgb().Value == s.Background.Value;
        if (_scroll.SelectedIndex != (int)s.Scroll) _scroll.SelectedIndex = (int)s.Scroll;
    }

    private UIElement LayoutCard(string label, UIElement art, Func<PageSettings, bool> isOn, Func<PageSettings, PageSettings> apply)
    {
        var card = new Border
        {
            Width = 74, Height = 66, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(2),
            Child = art, Padding = new Thickness(6),
        };
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(card);
        var t = Theme.Text(label, 11, color: Theme.TextSecondary);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.TextWrapping = TextWrapping.Wrap;
        t.TextAlignment = TextAlignment.Center;
        t.MaxWidth = 78;
        stack.Children.Add(t);
        var b = new Button { Content = stack, Padding = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, label);
        b.Click += (_, _) => Change(apply);
        _layoutCards.Add((isOn, card));
        return b;
    }

    private static UIElement Shape(double w, double h) => new Rectangle
    {
        Width = w, Height = h, RadiusX = 3, RadiusY = 3, Stroke = new SolidColorBrush(Theme.Accent), StrokeThickness = 1.6,
        Fill = new SolidColorBrush(Colors.White), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    private static UIElement Stacked()
    {
        var s = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        s.Children.Add(Shape(22, 22));
        s.Children.Add(Shape(22, 22));
        return s;
    }

    private static UIElement Infinite()
    {
        var g = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(new Rectangle { Width = 24, Height = 46, RadiusX = 3, RadiusY = 3, Stroke = new SolidColorBrush(Theme.Accent), StrokeThickness = 1.6, StrokeDashArray = new DoubleCollection { 3, 2 }, Fill = new SolidColorBrush(Colors.White) });
        return g;
    }
}
