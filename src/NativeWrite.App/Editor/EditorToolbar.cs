using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NativeWrite.App.Controls;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Profiles;

namespace NativeWrite.App.Editor;

/// <summary>
/// The persistent white handwriting toolbar. Tools keep fixed positions (muscle memory).
/// Tapping the already-selected tool opens its floating settings panel.
/// </summary>
public sealed class EditorToolbar : Grid
{
    private readonly EditorView _view;
    private readonly DeviceProfile _profile;
    private readonly double _btn, _icon;
    private readonly Dictionary<ToolKind, ToolButton> _toolButtons = new();
    private readonly List<ColorSwatch> _swatches = new();
    private readonly List<WidthSample> _widths = new();
    private ToolButton? _undo, _redo;

    public EditorToolbar(EditorView view, DeviceProfile profile, double scale, bool bottom, bool leftHanded)
    {
        _view = view;
        _profile = profile;
        _btn = profile.ToolbarButtonSize * scale;
        _icon = profile.ToolbarIconSize * scale;
        Height = profile.ToolbarHeight * scale;
        Background = new SolidColorBrush(Theme.Surface);
        BorderBrush = new SolidColorBrush(Theme.Divider);
        BorderThickness = bottom ? new Thickness(0, 1, 0, 0) : new Thickness(0, 0, 0, 1);

        var groups = new List<UIElement>
        {
            ToolGroup(),
            Separator(),
            ColorGroup(),
            Separator(),
            WidthGroup(),
            Separator(),
            UndoGroup(),
            Separator(),
            ExtraGroup(),
        };
        if (bottom && leftHanded) groups.Reverse(); // keep undo/redo nearest the free hand

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        foreach (var g in groups) row.Children.Add(g);
        Children.Add(new ScrollViewer
        {
            Content = row,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        });
        Refresh();
    }

    private UIElement Separator() => new Border { Width = 1, Height = _btn * 0.55, Margin = new Thickness(8, 0, 8, 0), Background = new SolidColorBrush(Theme.Divider), VerticalAlignment = VerticalAlignment.Center };

    private StackPanel Row() => new() { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };

    private UIElement ToolGroup()
    {
        var row = Row();
        AddTool(row, ToolKind.Ballpoint, new ToolButton(Glyphs.Pen, "Pen (P)", _btn, _icon));
        AddTool(row, ToolKind.Highlighter, new ToolButton(Glyphs.Highlighter, "Highlighter (H)", _btn, _icon));
        AddTool(row, ToolKind.StrokeEraser, new ToolButton(Glyphs.Eraser, "Eraser (E)", _btn, _icon));
        AddTool(row, ToolKind.Lasso, new ToolButton(LassoIcon.Create(_icon), "Lasso select (L)", _btn));
        return row;
    }

    private void AddTool(Panel row, ToolKind kind, ToolButton b)
    {
        b.Click += (_, _) => _view.OnToolButton(kind, b);
        _toolButtons[kind] = b;
        row.Children.Add(b);
    }

    private UIElement ColorGroup()
    {
        var row = Row();
        var prefs = _view.Prefs;
        int n = Math.Min(_profile.QuickColorCount, prefs.QuickColors.Count);
        for (int i = 0; i < n; i++)
        {
            int index = i;
            var sw = new ColorSwatch(prefs.QuickColors[i].ToColor(), $"Colour {i + 1}", _btn * 0.85);
            sw.Click += (_, _) => _view.OnQuickColor(prefs.QuickColors[index]);
            sw.RightTapped += (_, e) => { _view.EditQuickColor(index, sw); e.Handled = true; };
            sw.Holding += (_, e) => { if (e.HoldingState == Microsoft.UI.Input.HoldingState.Started) _view.EditQuickColor(index, sw); };
            _swatches.Add(sw);
            row.Children.Add(sw);
        }
        return row;
    }

    private UIElement WidthGroup()
    {
        var row = Row();
        var presets = _view.Prefs.WidthPresetsMm;
        double[] visual = { 2, 4, 7 };
        for (int i = 0; i < presets.Count && i < 3; i++)
        {
            int index = i;
            var w = new WidthSample(visual[i] * _btn / 40, $"Thickness {presets[i]:0.#} mm", _btn * 0.9, _btn);
            w.Click += (_, _) => _view.OnWidthPreset(presets[index]);
            _widths.Add(w);
            row.Children.Add(w);
        }
        return row;
    }

    private UIElement UndoGroup()
    {
        var row = Row();
        double size = _profile.ShowLargeUndoRedo ? _btn * 1.15 : _btn;
        _undo = new ToolButton(Glyphs.Undo, "Undo (Ctrl+Z)", size, _icon * (_profile.ShowLargeUndoRedo ? 1.15 : 1));
        _redo = new ToolButton(Glyphs.Redo, "Redo (Ctrl+Y)", size, _icon * (_profile.ShowLargeUndoRedo ? 1.15 : 1));
        _undo.Click += (_, _) => _view.Controller.PerformUndo();
        _redo.Click += (_, _) => _view.Controller.PerformRedo();
        row.Children.Add(_undo);
        row.Children.Add(_redo);
        return row;
    }

    private UIElement ExtraGroup()
    {
        var row = Row();
        if (_profile.ShowQuickPageButton)
        {
            var add = new ToolButton(Glyphs.Add, "Add page", _btn, _icon);
            add.Click += (_, _) => _view.Controller.AddPage();
            row.Children.Add(add);
        }
        var img = new ToolButton(Glyphs.Picture, "Insert image", _btn, _icon);
        img.Click += async (_, _) => await _view.InsertImageFromFileAsync();
        row.Children.Add(img);
        if (_profile.ShowCaptureButton)
        {
            var cap = new ToolButton(Glyphs.Camera, "Capture screen", _btn, _icon);
            cap.Click += (_, _) => _view.RequestScreenCapture();
            row.Children.Add(cap);
        }
        var style = new ToolButton(Glyphs.Style, "Note style", _btn, _icon);
        style.Click += (_, _) => _view.ShowNoteStyle(style);
        row.Children.Add(style);
        var settings = new ToolButton(Glyphs.Page, "Page settings", _btn, _icon);
        settings.Click += (_, _) => _view.ShowPageSettings(settings);
        row.Children.Add(settings);
        var more = new ToolButton(Glyphs.More, "More tools", _btn, _icon);
        more.Click += (_, _) => _view.ShowToolbarOverflow(more);
        row.Children.Add(more);
        return row;
    }

    /// <summary>Updates selected states from the controller (tool, colour, width, undo availability).</summary>
    public void Refresh()
    {
        var c = _view.Controller;
        var tool = c.ActiveTool;
        foreach (var (kind, b) in _toolButtons)
        {
            b.IsSelected = kind switch
            {
                ToolKind.Ballpoint => tool is ToolKind.Ballpoint or ToolKind.Fountain or ToolKind.Pencil or ToolKind.Marker,
                ToolKind.StrokeEraser => tool.IsEraser(),
                _ => kind == tool,
            };
        }
        var style = c.CurrentStyle;
        var activeInk = tool.IsInkTool() ? tool : c.Prefs.LastPenTool;
        var state = c.Prefs.GetTool(activeInk);
        foreach (var sw in _swatches) sw.IsSelected = sw.Color.ToArgb().Value == state.Color.Value;
        for (int i = 0; i < _widths.Count; i++)
        {
            _widths[i].IsSelected = MathF.Abs(c.Prefs.WidthPresetsMm[i] - state.WidthMm) < 0.01f;
            _widths[i].SetColor(state.Color.ToColor() is var col && col.A == 0 ? Theme.TextPrimary : col);
        }
        if (_undo is not null) _undo.IsEnabled = c.Undo.CanUndo;
        if (_redo is not null) _redo.IsEnabled = c.Undo.CanRedo;
    }

    public void RefreshSwatch(int index, Windows.UI.Color color)
    {
        if (index < _swatches.Count) _swatches[index].SetColor(color);
        Refresh();
    }
}
