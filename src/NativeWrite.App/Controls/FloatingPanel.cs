using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace NativeWrite.App.Controls;

/// <summary>
/// Rounded white floating panel (pen settings, Note style, Page settings...). The document
/// stays visible behind it; tapping outside dismisses it.
/// </summary>
public class FloatingPanel
{
    private readonly Popup _popup;
    private readonly Border _card;
    private readonly Grid _layout;
    private readonly ContentPresenter _body;
    private readonly TextBlock _title;

    public FloatingPanel(string title, double width, double textSize = 14, bool showClose = true)
    {
        Width = width;
        _title = Theme.Text(title, textSize + 4, bold: true);
        _body = new ContentPresenter();
        _layout = new Grid { RowSpacing = 10 };
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(_title);
        HeaderActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        if (showClose)
        {
            var close = new ToolButton(Glyphs.Close, "Close", 32, 12);
            close.Click += (_, _) => Hide();
            HeaderActions.Children.Add(close);
        }
        Grid.SetColumn(HeaderActions, 1);
        header.Children.Add(HeaderActions);
        _layout.Children.Add(header);
        Grid.SetRow(_body, 1);
        _layout.Children.Add(_body);

        _card = new Border
        {
            Width = width,
            Background = new SolidColorBrush(Theme.Surface),
            CornerRadius = new CornerRadius(24),
            Padding = new Thickness(20, 16, 20, 18),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(20, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            Child = _layout,
            Shadow = new ThemeShadow(),
            Translation = new Vector3(0, 0, 40),
        };
        _popup = new Popup { Child = _card, IsLightDismissEnabled = true };
        if (!Theme.ReduceMotion)
            _popup.ChildTransitions = new TransitionCollection { new PopupThemeTransition() };
        _popup.Closed += (_, _) => Closed?.Invoke();
    }

    public double Width { get; }
    public StackPanel HeaderActions { get; }
    public bool IsOpen => _popup.IsOpen;
    public event Action? Closed;

    public string Title { get => _title.Text; set => _title.Text = value; }

    public UIElement? Body
    {
        get => _body.Content as UIElement;
        set => _body.Content = value;
    }

    public double MaxHeight { get => _card.MaxHeight; set => _card.MaxHeight = value; }

    /// <summary>Opens below (or above) the anchor, kept inside the window.</summary>
    public void ShowAt(FrameworkElement anchor, bool preferAbove = false)
    {
        var root = anchor.XamlRoot;
        _popup.XamlRoot = root;
        var t = anchor.TransformToVisual(null);
        var p = t.TransformPoint(new Windows.Foundation.Point(0, 0));
        _card.Measure(new Windows.Foundation.Size(Width, root.Size.Height - 40));
        double h = _card.DesiredSize.Height;
        double x = p.X + anchor.ActualWidth / 2 - Width / 2;
        double y = preferAbove ? p.Y - h - 10 : p.Y + anchor.ActualHeight + 8;
        if (y + h > root.Size.Height - 8) y = Math.Max(8, p.Y - h - 10);
        if (y < 8) y = 8;
        x = Math.Clamp(x, 8, Math.Max(8, root.Size.Width - Width - 8));
        _popup.HorizontalOffset = x;
        _popup.VerticalOffset = y;
        _popup.IsOpen = true;
    }

    /// <summary>Opens centred over the given root element (large panels).</summary>
    public void ShowCentered(FrameworkElement root)
    {
        _popup.XamlRoot = root.XamlRoot;
        _card.Measure(new Windows.Foundation.Size(Width, root.ActualHeight - 40));
        _popup.HorizontalOffset = Math.Max(8, (root.ActualWidth - Width) / 2);
        _popup.VerticalOffset = Math.Max(8, (root.ActualHeight - _card.DesiredSize.Height) / 2);
        _popup.IsOpen = true;
    }

    public void Hide() => _popup.IsOpen = false;
}
