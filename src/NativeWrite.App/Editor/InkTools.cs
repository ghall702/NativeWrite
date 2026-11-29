using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NativeWrite.App.Controls;
using NativeWrite.App.Panels;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Settings;

namespace NativeWrite.App.Editor;

/// <summary>What the ink toolbar and tool panels need from the screen hosting them.</summary>
public interface IInkToolHost
{
    EditorController Controller { get; }
    AppPreferences Prefs { get; }
    InkCanvasHost Canvas { get; }
    void OnToolButton(ToolKind kind, ToolButton button);
    void OnQuickColor(ArgbColor color);
    void EditQuickColor(int index, FrameworkElement anchor);
    void OnWidthPreset(float mm);
    void ToolSettingsChanged();
    void OpenPanel(FloatingPanel panel, FrameworkElement anchor, bool centered = false);
}

/// <summary>An extra toolbar button contributed by the hosting screen (insert image, note style, search…).</summary>
public sealed record ToolbarAction(string Glyph, string Name, Action<FrameworkElement> Invoke, UIElement? Icon = null);

/// <summary>
/// Shared ink-tool behaviour for every screen with handwriting (notebook, PDF, slide show):
/// Samsung Notes-style second-tap panels, quick colours, width presets, remembered preferences.
/// </summary>
public sealed class InkTools : IInkToolHost
{
    private readonly FrameworkElement _root;
    private readonly Action _savePrefs;
    private readonly Func<bool> _bottomToolbar;
    private FloatingPanel? _openPanel;

    public InkTools(InkCanvasHost canvas, AppPreferences prefs, FrameworkElement root, Action savePrefs, Func<bool> bottomToolbar)
    {
        Canvas = canvas;
        Prefs = prefs;
        _root = root;
        _savePrefs = savePrefs;
        _bottomToolbar = bottomToolbar;
    }

    public EditorToolbar? Toolbar { get; set; }
    public InkCanvasHost Canvas { get; }
    public EditorController Controller => Canvas.Controller;
    public AppPreferences Prefs { get; }

    public void OnToolButton(ToolKind kind, ToolButton button)
    {
        var c = Controller;
        bool isCurrent = kind switch
        {
            ToolKind.Ballpoint => c.ActiveTool is ToolKind.Ballpoint or ToolKind.Fountain or ToolKind.Pencil or ToolKind.Marker,
            ToolKind.StrokeEraser => c.ActiveTool.IsEraser(),
            _ => c.ActiveTool == kind,
        };
        if (isCurrent)
        {
            // Second tap on the selected tool opens its settings, as on Samsung Notes.
            switch (kind)
            {
                case ToolKind.Ballpoint: OpenPanel(new PenPanel(this, highlighter: false), button); break;
                case ToolKind.Highlighter: OpenPanel(new PenPanel(this, highlighter: true), button); break;
                case ToolKind.StrokeEraser: OpenPanel(new EraserPanel(this), button); break;
                case ToolKind.Lasso: OpenPanel(new LassoPanel(this), button); break;
            }
            return;
        }
        c.SetTool(kind switch
        {
            ToolKind.Ballpoint => Prefs.LastPenTool is ToolKind.Highlighter ? ToolKind.Ballpoint : Prefs.LastPenTool,
            ToolKind.StrokeEraser => Prefs.LastEraser,
            _ => kind,
        });
        _savePrefs();
    }

    private ToolKind CurrentInkTool => Controller.ActiveTool.IsInkTool() ? Controller.ActiveTool : Prefs.LastPenTool;

    public void OnQuickColor(ArgbColor color)
    {
        var tool = CurrentInkTool;
        Prefs.Tools[tool] = Prefs.GetTool(tool) with { Color = color };
        if (!Controller.ActiveTool.IsInkTool()) Controller.SetTool(tool);
        Toolbar?.Refresh();
        _savePrefs();
    }

    public void EditQuickColor(int index, FrameworkElement anchor)
    {
        var picker = new ColorPicker { Color = Prefs.QuickColors[index].ToColor(), IsAlphaEnabled = false, IsMoreButtonVisible = false, ColorSpectrumShape = ColorSpectrumShape.Ring };
        var flyout = new Flyout { Content = picker };
        flyout.Closed += (_, _) =>
        {
            Prefs.QuickColors[index] = picker.Color.ToArgb();
            Toolbar?.RefreshSwatch(index, picker.Color);
            OnQuickColor(Prefs.QuickColors[index]);
        };
        flyout.ShowAt(anchor);
    }

    public void OnWidthPreset(float mm)
    {
        var tool = CurrentInkTool;
        float w = tool == ToolKind.Highlighter ? mm * 6 : mm;
        Prefs.Tools[tool] = Prefs.GetTool(tool) with { WidthMm = w };
        if (!Controller.ActiveTool.IsInkTool()) Controller.SetTool(tool);
        Toolbar?.Refresh();
        _savePrefs();
    }

    public void ToolSettingsChanged()
    {
        Toolbar?.Refresh();
        _savePrefs();
    }

    public void OpenPanel(FloatingPanel panel, FrameworkElement anchor, bool centered = false)
    {
        _openPanel?.Hide();
        _openPanel = panel;
        panel.Closed += () => { if (_openPanel == panel) _openPanel = null; Canvas.Focus(FocusState.Programmatic); };
        if (centered) panel.ShowCentered(_root); else panel.ShowAt(anchor, preferAbove: _bottomToolbar());
    }

    public void ClosePanels() => _openPanel?.Hide();
}
