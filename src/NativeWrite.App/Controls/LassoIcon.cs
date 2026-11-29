using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace NativeWrite.App.Controls;

/// <summary>Dashed lasso loop icon (no suitable font glyph exists).</summary>
public static class LassoIcon
{
    public static UIElement Create(double size)
    {
        var g = new Grid { Width = size, Height = size };
        g.Children.Add(new Ellipse
        {
            Width = size * 0.95, Height = size * 0.7,
            Stroke = new SolidColorBrush(Theme.TextPrimary), StrokeThickness = Math.Max(1.2, size / 13),
            StrokeDashArray = new DoubleCollection { 2.2, 1.6 },
            VerticalAlignment = VerticalAlignment.Top,
        });
        g.Children.Add(new Ellipse
        {
            Width = size * 0.22, Height = size * 0.22, Fill = new SolidColorBrush(Theme.TextPrimary),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(size * 0.12, 0, 0, 0),
        });
        return g;
    }
}
