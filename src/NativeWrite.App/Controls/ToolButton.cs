using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace NativeWrite.App.Controls;

/// <summary>Flat icon button with a subtle rounded selected state (toolbar and panels).</summary>
public sealed class ToolButton : Button
{
    private bool _isSelected;

    public ToolButton(string glyph, string name, double size = 40, double iconSize = 18) : this(Theme.Glyph(glyph, iconSize), name, size) { }

    public ToolButton(UIElement content, string name, double size = 40)
    {
        Content = content;
        Width = Height = size;
        Padding = new Thickness(0);
        Background = new SolidColorBrush(Colors.Transparent);
        BorderBrush = new SolidColorBrush(Colors.Transparent);
        BorderThickness = new Thickness(0);
        CornerRadius = new CornerRadius(size * 0.28);
        HorizontalContentAlignment = HorizontalAlignment.Center;
        VerticalContentAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(this, name);
        ToolTipService.SetToolTip(this, name);
        UseSystemFocusVisuals = true;
        IsTabStop = true;
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            _isSelected = value;
            Background = new SolidColorBrush(value ? Theme.Selected : Colors.Transparent);
            if (Content is FontIcon fi) fi.Foreground = new SolidColorBrush(value ? Theme.Accent : Theme.TextPrimary);
            AutomationProperties.SetItemStatus(this, value ? "Selected" : "");
        }
    }

    public void SetGlyph(string glyph)
    {
        if (Content is FontIcon fi) fi.Glyph = glyph;
    }
}

/// <summary>Circular colour swatch; selected state shows a ring.</summary>
public sealed class ColorSwatch : Button
{
    private readonly Microsoft.UI.Xaml.Shapes.Ellipse _dot;
    private readonly Microsoft.UI.Xaml.Shapes.Ellipse _ring;
    private bool _selected;

    public ColorSwatch(Windows.UI.Color color, string name, double size = 32)
    {
        Color = color;
        Width = Height = size;
        Padding = new Thickness(0);
        Background = new SolidColorBrush(Colors.Transparent);
        BorderThickness = new Thickness(0);
        CornerRadius = new CornerRadius(size / 2);
        var g = new Grid();
        _ring = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = size - 2, Height = size - 2, StrokeThickness = 2, Stroke = new SolidColorBrush(Colors.Transparent) };
        _dot = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = size * 0.62, Height = size * 0.62, Fill = new SolidColorBrush(color),
            Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(40, 0, 0, 0)), StrokeThickness = 1,
        };
        g.Children.Add(_ring);
        g.Children.Add(_dot);
        Content = g;
        AutomationProperties.SetName(this, name);
        ToolTipService.SetToolTip(this, name);
    }

    public Windows.UI.Color Color { get; private set; }

    public void SetColor(Windows.UI.Color c)
    {
        Color = c;
        _dot.Fill = new SolidColorBrush(c);
    }

    public bool IsSelected
    {
        get => _selected;
        set
        {
            _selected = value;
            _ring.Stroke = new SolidColorBrush(value ? Color : Colors.Transparent);
            AutomationProperties.SetItemStatus(this, value ? "Selected" : "");
        }
    }
}

/// <summary>Button that shows a horizontal line sample of a given visual thickness.</summary>
public sealed class WidthSample : Button
{
    private readonly Border _line;
    private bool _selected;

    public WidthSample(double visualThickness, string name, double width = 40, double height = 40)
    {
        Width = width; Height = height;
        Padding = new Thickness(0);
        Background = new SolidColorBrush(Colors.Transparent);
        BorderThickness = new Thickness(0);
        CornerRadius = new CornerRadius(10);
        _line = new Border
        {
            Width = width * 0.6, Height = Math.Clamp(visualThickness, 1.5, height * 0.4),
            CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Theme.TextPrimary),
        };
        Content = _line;
        AutomationProperties.SetName(this, name);
        ToolTipService.SetToolTip(this, name);
    }

    public void SetThickness(double t) => _line.Height = Math.Clamp(t, 1.5, Height * 0.4);
    public void SetColor(Windows.UI.Color c) => _line.Background = new SolidColorBrush(c);

    public bool IsSelected
    {
        get => _selected;
        set { _selected = value; Background = new SolidColorBrush(value ? Theme.Selected : Colors.Transparent); }
    }
}

/// <summary>Pill-style segmented tabs (Note style categories, panel modes).</summary>
public sealed class PillTabs : StackPanel
{
    private readonly List<Button> _buttons = new();
    public event Action<int>? SelectionChanged;
    public int SelectedIndex { get; private set; }

    public PillTabs(IEnumerable<string> labels, double fontSize = 14)
    {
        Orientation = Orientation.Horizontal;
        Spacing = 4;
        int i = 0;
        foreach (var label in labels)
        {
            int index = i++;
            var b = new Button
            {
                Content = Theme.Text(label, fontSize),
                Padding = new Thickness(16, 7, 16, 7),
                CornerRadius = new CornerRadius(18),
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
            };
            AutomationProperties.SetName(b, label);
            b.Click += (_, _) => Select(index);
            _buttons.Add(b);
            Children.Add(b);
        }
        Select(0, raise: false);
    }

    public void Select(int index, bool raise = true)
    {
        SelectedIndex = index;
        for (int i = 0; i < _buttons.Count; i++)
        {
            bool sel = i == index;
            _buttons[i].Background = new SolidColorBrush(sel ? Theme.Selected : Colors.Transparent);
            if (_buttons[i].Content is TextBlock tb)
            {
                tb.FontWeight = sel ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
                tb.Foreground = new SolidColorBrush(sel ? Theme.TextPrimary : Theme.TextSecondary);
            }
        }
        if (raise) SelectionChanged?.Invoke(index);
    }
}
