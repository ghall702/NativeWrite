using System.Numerics;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NativeWrite.App.Rendering;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Templates;

namespace NativeWrite.App.Controls;

/// <summary>Accurate miniature of a paper template (rendered by the real template engine).</summary>
public sealed class TemplateThumbnail : Grid
{
    private readonly CanvasControl _canvas;
    private readonly Border _frame;
    private readonly Border _check;
    private string _templateId;
    private SizeMm _size;
    private ArgbColor _paper;

    public TemplateThumbnail(string templateId, SizeMm size, ArgbColor paper, double width)
    {
        _templateId = templateId; _size = size; _paper = paper;
        Width = width;
        Height = width / size.AspectRatio;
        _canvas = new CanvasControl { ClearColor = Colors.Transparent };
        _canvas.Draw += (s, a) =>
        {
            float scale = (float)(s.ActualWidth / _size.Width);
            if (scale <= 0) return;
            a.DrawingSession.Transform = Matrix3x2.CreateScale(scale);
            var t = TemplateRegistry.Get(_templateId);
            a.DrawingSession.FillRectangle(0, 0, _size.Width, _size.Height, _paper.ToColor());
            t.Render(new Win2DTemplateCanvas(a.DrawingSession, scale * 1.5f), _size, _paper);
        };
        _frame = new Border
        {
            Child = _canvas, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Theme.Divider),
        };
        _check = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = new SolidColorBrush(Theme.Accent),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -6, -6, 0),
            Child = Theme.Glyph(Glyphs.Check, 11, Colors.White), Visibility = Visibility.Collapsed,
        };
        ((FontIcon)_check.Child).HorizontalAlignment = HorizontalAlignment.Center;
        Children.Add(_frame);
        Children.Add(_check);
    }

    public void Update(string templateId, SizeMm size, ArgbColor paper)
    {
        _templateId = templateId; _size = size; _paper = paper;
        Height = Width / size.AspectRatio;
        _canvas.Invalidate();
    }

    public bool IsSelected
    {
        set
        {
            _frame.BorderBrush = new SolidColorBrush(value ? Theme.Accent : Theme.Divider);
            _frame.BorderThickness = new Thickness(value ? 2 : 1);
            _check.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
