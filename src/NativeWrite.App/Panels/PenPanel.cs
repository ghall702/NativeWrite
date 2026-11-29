using System.Numerics;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NativeWrite.App.Controls;
using NativeWrite.App.Editor;
using NativeWrite.App.Rendering;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Profiles;

namespace NativeWrite.App.Panels;

/// <summary>Pen / highlighter settings: pen type, size, opacity, colour, pressure feel, favourites.</summary>
public sealed class PenPanel : FloatingPanel
{
    public static readonly uint[] Palette =
    {
        0x1A1A1A, 0x6B7280, 0xE5383B, 0xF77F00, 0xFCBF49, 0xFFE14D, 0x2A9D4B, 0x2EC4B6,
        0x2463EB, 0x1B2A6B, 0x8E44AD, 0xE76F9C, 0x8B5E3C, 0xFFFFFF,
    };

    private readonly IInkToolHost _view;
    private readonly bool _highlighter;
    private readonly CanvasControl _preview;
    private readonly Slider _size;
    private readonly TextBlock _sizeText;
    private readonly Slider? _opacity;
    private readonly List<(ToolKind Kind, Border Holder)> _pens = new();
    private readonly List<ColorSwatch> _swatches = new();
    private readonly StackPanel _favorites = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private ToolKind _tool;

    public PenPanel(IInkToolHost view, bool highlighter)
        : base(highlighter ? "Highlighter" : "Pen", DeviceProfile.For(view.Prefs.Profile).PanelWidth, DeviceProfile.For(view.Prefs.Profile).PanelTextSize)
    {
        _view = view;
        _highlighter = highlighter;
        _tool = highlighter ? ToolKind.Highlighter : (view.Controller.ActiveTool.IsInkTool() && view.Controller.ActiveTool != ToolKind.Highlighter ? view.Controller.ActiveTool : view.Prefs.LastPenTool);
        double text = DeviceProfile.For(view.Prefs.Profile).PanelTextSize;

        var star = new ToolButton(Glyphs.Star, "Add to favourites", 32, 14);
        star.Click += (_, _) => AddFavorite();
        HeaderActions.Children.Insert(0, star);

        var body = new StackPanel { Spacing = 14 };

        if (!highlighter)
        {
            var pens = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var (kind, name) in new[] { (ToolKind.Ballpoint, "Ballpoint pen"), (ToolKind.Fountain, "Fountain pen"), (ToolKind.Pencil, "Pencil"), (ToolKind.Marker, "Marker") })
            {
                var illus = PenIllustration(kind, 46, 86);
                var holder = new Border { Child = illus, CornerRadius = new CornerRadius(10), Padding = new Thickness(4) };
                var btn = new Button { Content = holder, Padding = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0) };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, name);
                ToolTipService.SetToolTip(btn, name);
                btn.Click += (_, _) => SelectTool(kind);
                _pens.Add((kind, holder));
                pens.Children.Add(btn);
            }
            body.Children.Add(pens);
        }

        _preview = new CanvasControl { Height = 54, ClearColor = Colors.Transparent };
        _preview.Draw += DrawPreview;
        body.Children.Add(new Border { Child = _preview, Background = new SolidColorBrush(Theme.Workspace), CornerRadius = new CornerRadius(12) });

        // Size: − slider + with value, as on Samsung Notes.
        _sizeText = Theme.Text("", text - 1, color: Theme.TextSecondary);
        _sizeText.HorizontalAlignment = HorizontalAlignment.Center;
        _size = new Slider { StepFrequency = 0.05, Minimum = 0.1, Maximum = 4, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_size, "Size");
        _size.ValueChanged += (_, e) => { Update(s => s with { WidthMm = (float)e.NewValue }); };
        body.Children.Add(_sizeText);
        body.Children.Add(SliderRow(_size, 0.05));

        if (highlighter || _tool is ToolKind.Marker or ToolKind.Pencil)
        {
            _opacity = new Slider { Minimum = 10, Maximum = 100, StepFrequency = 1 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_opacity, "Opacity");
            _opacity.ValueChanged += (_, e) => Update(s => s with { Opacity = (float)(e.NewValue / 100) });
            body.Children.Add(Theme.Text("Opacity", text - 1, color: Theme.TextSecondary));
            body.Children.Add(SliderRow(_opacity, 5));
        }

        // Colour strip.
        var colors = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, MaximumRowsOrColumns = 7, ItemWidth = 40, ItemHeight = 40, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var rgb in Palette)
        {
            var c = ArgbColor.FromRgb(rgb);
            var sw = new ColorSwatch(c.ToColor(), $"#{rgb:X6}", 38);
            sw.Click += (_, _) => Update(s => s with { Color = c });
            _swatches.Add(sw);
            colors.Children.Add(sw);
        }
        var custom = new ToolButton(Glyphs.Add, "Custom colour", 38, 14);
        custom.Click += (_, _) => PickCustom(custom);
        colors.Children.Add(custom);
        body.Children.Add(colors);

        if (!highlighter)
        {
            var feel = new PillTabs(new[] { "Soft", "Normal", "Firm" }, text - 1);
            feel.Select(view.Prefs.PressureCurve switch { "soft" => 0, "firm" => 2, _ => 1 }, raise: false);
            feel.SelectionChanged += i =>
            {
                view.Prefs.PressureCurve = i switch { 0 => "soft", 2 => "firm", _ => "normal" };
                StrokeGeometryBuilder.PressureCurve = PressureCurve.FromPreset(view.Prefs.PressureCurve);
                view.Canvas.Controller.Renderer.InvalidateAll();
                view.Canvas.InvalidateDry();
                view.ToolSettingsChanged();
                _preview.Invalidate();
            };
            var feelRow = new StackPanel { Spacing = 6 };
            feelRow.Children.Add(Theme.Text("Pressure sensitivity", text - 1, color: Theme.TextSecondary));
            feelRow.Children.Add(feel);
            body.Children.Add(feelRow);
        }

        body.Children.Add(_favorites);
        Body = body;
        RefreshFromState();
        RebuildFavorites();
    }

    private static UIElement SliderRow(Slider slider, double step)
    {
        var g = new Grid { ColumnSpacing = 6 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var minus = new ToolButton("", "Decrease", 32, 12);
        var plus = new ToolButton(Glyphs.Add, "Increase", 32, 12);
        minus.Click += (_, _) => slider.Value = Math.Max(slider.Minimum, slider.Value - step);
        plus.Click += (_, _) => slider.Value = Math.Min(slider.Maximum, slider.Value + step);
        g.Children.Add(minus);
        Grid.SetColumn(slider, 1); g.Children.Add(slider);
        Grid.SetColumn(plus, 2); g.Children.Add(plus);
        return g;
    }

    private void SelectTool(ToolKind kind)
    {
        _tool = kind;
        _view.Controller.SetTool(kind);
        RefreshFromState();
        _view.ToolSettingsChanged();
    }

    private bool _refreshing;

    private void RefreshFromState()
    {
        _refreshing = true;
        var st = _view.Prefs.GetTool(_tool);
        (_size.Minimum, _size.Maximum) = _tool switch
        {
            ToolKind.Highlighter => (2.0, 15.0),
            ToolKind.Marker => (0.5, 8.0),
            _ => (0.1, 4.0),
        };
        _size.Value = st.WidthMm;
        _sizeText.Text = $"{st.WidthMm:0.0#} mm";
        if (_opacity is not null) _opacity.Value = st.Opacity * 100;
        foreach (var (kind, holder) in _pens)
        {
            bool sel = kind == _tool;
            holder.Background = new SolidColorBrush(sel ? Theme.Selected : Colors.Transparent);
            holder.Translation = new Vector3(0, sel ? -6 : 0, 0);
            if (holder.Child is CanvasControl cc) cc.Invalidate();
        }
        foreach (var sw in _swatches) sw.IsSelected = sw.Color.ToArgb().Value == st.Color.Value;
        _preview.Invalidate();
        _refreshing = false;
    }

    private void Update(Func<NativeWrite.Core.Settings.ToolState, NativeWrite.Core.Settings.ToolState> f)
    {
        if (_refreshing) return;
        _view.Prefs.Tools[_tool] = f(_view.Prefs.GetTool(_tool));
        if (_view.Controller.ActiveTool != _tool) _view.Controller.SetTool(_tool);
        RefreshFromState();
        _view.ToolSettingsChanged();
    }

    private void PickCustom(FrameworkElement anchor)
    {
        var picker = new ColorPicker { Color = _view.Prefs.GetTool(_tool).Color.ToColor(), IsAlphaEnabled = false, ColorSpectrumShape = ColorSpectrumShape.Ring };
        var fly = new Flyout { Content = picker };
        fly.Closed += (_, _) => Update(s => s with { Color = picker.Color.ToArgb() });
        fly.ShowAt(anchor);
    }

    private void AddFavorite()
    {
        var style = _view.Prefs.StyleFor(_tool);
        if (_view.Prefs.FavoritePens.Contains(style)) return;
        _view.Prefs.FavoritePens.Add(style);
        if (_view.Prefs.FavoritePens.Count > 8) _view.Prefs.FavoritePens.RemoveAt(0);
        RebuildFavorites();
        _view.ToolSettingsChanged();
    }

    private void RebuildFavorites()
    {
        _favorites.Children.Clear();
        foreach (var fav in _view.Prefs.FavoritePens.Where(f => (f.Tool == ToolKind.Highlighter) == _highlighter))
        {
            var illus = PenIllustration(fav.Tool, 26, 44, fav.Color);
            var b = new Button { Content = illus, Padding = new Thickness(2), Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0) };
            ToolTipService.SetToolTip(b, $"{fav.Tool} {fav.WidthMm:0.0} mm");
            b.Click += (_, _) =>
            {
                _view.Prefs.Tools[fav.Tool] = new(fav.Color, fav.WidthMm, fav.Opacity);
                _tool = fav.Tool;
                _view.Controller.SetTool(fav.Tool);
                RefreshFromState();
                _view.ToolSettingsChanged();
            };
            b.RightTapped += (_, _) => { _view.Prefs.FavoritePens.Remove(fav); RebuildFavorites(); _view.ToolSettingsChanged(); };
            _favorites.Children.Add(b);
        }
    }

    private void DrawPreview(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var st = _view.Prefs.GetTool(_tool);
        float w = (float)sender.ActualWidth, h = (float)sender.ActualHeight;
        const float scale = 3.2f; // DIP per mm, fixed so size changes are visible
        var pts = new InkPoint[60];
        bool pressure = _tool != ToolKind.Highlighter && _tool != ToolKind.Marker;
        for (int i = 0; i < pts.Length; i++)
        {
            float t = i / (float)(pts.Length - 1);
            float x = (16 + t * (w - 32)) / scale, y = (h / 2 + MathF.Sin(t * MathF.PI * 2) * h * 0.22f) / scale;
            pts[i] = new InkPoint(x, y, 0.25f + 0.7f * MathF.Sin(t * MathF.PI), 0, 0, 0);
        }
        args.DrawingSession.Transform = Matrix3x2.CreateScale(scale);
        StrokeRenderer.DrawLive(args.DrawingSession, sender, pts, new StrokeStyle(_tool, st.Color, st.WidthMm, st.Opacity), pressure);
    }

    /// <summary>Simple original pen drawings (body, collar and a tool-specific tip in the ink colour).</summary>
    internal CanvasControl PenIllustration(ToolKind kind, double width, double height, ArgbColor? fixedColor = null)
    {
        var cc = new CanvasControl { Width = width, Height = height, ClearColor = Colors.Transparent };
        cc.Draw += (s, a) =>
        {
            var ds = a.DrawingSession;
            float w = (float)width, h = (float)height, cx = w / 2;
            var ink = (fixedColor ?? _view.Prefs.GetTool(kind).Color).ToColor();
            var body = Windows.UI.Color.FromArgb(255, 238, 239, 242);
            var edge = Windows.UI.Color.FromArgb(255, 200, 203, 210);
            float bw = w * 0.42f, tipH = h * 0.32f, top = h * 0.12f;
            ds.FillRoundedRectangle(cx - bw / 2, top + tipH, bw, h - top - tipH, 4, 4, body);
            ds.DrawRoundedRectangle(cx - bw / 2, top + tipH, bw, h - top - tipH, 4, 4, edge, 1);
            using var pb = new Microsoft.Graphics.Canvas.Geometry.CanvasPathBuilder(s);
            switch (kind)
            {
                case ToolKind.Fountain:
                    pb.BeginFigure(cx, top); pb.AddLine(cx + bw / 2, top + tipH * 0.75f); pb.AddLine(cx + bw / 2, top + tipH); pb.AddLine(cx - bw / 2, top + tipH); pb.AddLine(cx - bw / 2, top + tipH * 0.75f);
                    break;
                case ToolKind.Pencil:
                    pb.BeginFigure(cx, top); pb.AddLine(cx + bw / 2, top + tipH); pb.AddLine(cx - bw / 2, top + tipH);
                    break;
                case ToolKind.Marker:
                case ToolKind.Highlighter:
                    pb.BeginFigure(cx - bw * 0.3f, top); pb.AddLine(cx + bw * 0.3f, top + tipH * 0.25f); pb.AddLine(cx + bw / 2, top + tipH); pb.AddLine(cx - bw / 2, top + tipH);
                    break;
                default:
                    pb.BeginFigure(cx - 1.2f, top); pb.AddLine(cx + 1.2f, top); pb.AddLine(cx + bw / 2, top + tipH); pb.AddLine(cx - bw / 2, top + tipH);
                    break;
            }
            pb.EndFigure(Microsoft.Graphics.Canvas.Geometry.CanvasFigureLoop.Closed);
            using var tip = Microsoft.Graphics.Canvas.Geometry.CanvasGeometry.CreatePath(pb);
            if (kind == ToolKind.Pencil)
            {
                ds.FillGeometry(tip, Windows.UI.Color.FromArgb(255, 233, 196, 140));
                ds.FillCircle(cx, top + 3, 2.5f, ink);
            }
            else ds.FillGeometry(tip, kind == ToolKind.Highlighter ? Windows.UI.Color.FromArgb(200, ink.R, ink.G, ink.B) : ink);
            ds.FillRectangle(cx - bw / 2, top + tipH + 4, bw, 5, ink);
        };
        return cc;
    }
}

public sealed class EraserPanel : FloatingPanel
{
    public EraserPanel(IInkToolHost view) : base("Eraser", DeviceProfile.For(view.Prefs.Profile).PanelWidth, DeviceProfile.For(view.Prefs.Profile).PanelTextSize)
    {
        var body = new StackPanel { Spacing = 12 };
        var modes = new RadioButtons { MaxColumns = 1 };
        modes.Items.Add("Stroke eraser — removes whole strokes");
        modes.Items.Add("Area eraser — removes only what you touch");
        modes.SelectedIndex = view.Prefs.LastEraser == ToolKind.AreaEraser ? 1 : 0;
        var sizeLabel = Theme.Text($"Size {view.Prefs.EraserSizeMm:0} mm", 13, color: Theme.TextSecondary);
        var size = new Slider { Minimum = 2, Maximum = 40, StepFrequency = 1, Value = view.Prefs.EraserSizeMm, IsEnabled = modes.SelectedIndex == 1 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(size, "Eraser size");
        modes.SelectionChanged += (_, _) =>
        {
            var kind = modes.SelectedIndex == 1 ? ToolKind.AreaEraser : ToolKind.StrokeEraser;
            view.Controller.SetTool(kind);
            size.IsEnabled = kind == ToolKind.AreaEraser;
            view.ToolSettingsChanged();
        };
        size.ValueChanged += (_, e) => { view.Prefs.EraserSizeMm = (float)e.NewValue; sizeLabel.Text = $"Size {e.NewValue:0} mm"; view.ToolSettingsChanged(); };
        var all = new Button { Content = "Erase all on this page", HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(18) };
        all.Click += (_, _) => { view.Controller.EraseAllOnPage(); Hide(); };
        body.Children.Add(modes);
        body.Children.Add(sizeLabel);
        body.Children.Add(size);
        body.Children.Add(Theme.Text("Tip: the eraser end of your pen always erases.", 12, color: Theme.TextSecondary));
        body.Children.Add(all);
        Body = body;
    }
}

public sealed class LassoPanel : FloatingPanel
{
    public LassoPanel(IInkToolHost view) : base("Selection", DeviceProfile.For(view.Prefs.Profile).PanelWidth, DeviceProfile.For(view.Prefs.Profile).PanelTextSize)
    {
        var body = new StackPanel { Spacing = 10 };
        var images = new ToggleSwitch { Header = "Also select images and screenshots", IsOn = view.Prefs.LassoSelectsImages };
        images.Toggled += (_, _) => { view.Prefs.LassoSelectsImages = images.IsOn; view.ToolSettingsChanged(); };
        body.Children.Add(images);
        body.Children.Add(Theme.Text("Draw around handwriting to select it. Drag to move, drag a corner to resize.", 12, color: Theme.TextSecondary));
        ((TextBlock)body.Children[^1]).TextWrapping = TextWrapping.Wrap;
        Body = body;
    }
}
