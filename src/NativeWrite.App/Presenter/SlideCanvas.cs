using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NativeWrite.Present.Engine;
using Windows.Graphics.DirectX;
using Windows.System;

using Page = NativeWrite.Core.Document.Page;
using RectF = NativeWrite.Core.Geometry.RectF;

namespace NativeWrite.App.Presenter;

/// <summary>
/// The slide editing canvas. DeckCraft renders the slide (on a worker thread, from an immutable
/// snapshot); NativeWrite draws the selection handles and caret over it and routes pen, touch,
/// mouse and keyboard to DeckCraft's own tools, so every edit is an undoable engine command.
/// </summary>
public sealed partial class SlideCanvas : Grid
{
    private readonly DeckEngine _engine;
    private readonly CanvasControl _canvas;
    private CanvasBitmap? _slide;
    private int _slideIndex = -1;
    private (int W, int H) _rendered;
    private int _renderGen;
    private bool _renderQueued;
    private DeckState _state = new();
    private float _zoom = 1f;          // 1 = fit
    private Vector2 _pan;              // DIPs
    private uint? _activePointer;

    public SlideCanvas(DeckEngine engine)
    {
        _engine = engine;
        Background = new SolidColorBrush(Theme.Workspace);
        IsTabStop = true;
        AllowFocusOnInteraction = true;
        ManipulationMode = ManipulationModes.None;
        _canvas = new CanvasControl { ClearColor = Theme.Workspace };
        _canvas.Draw += OnDraw;
        Children.Add(_canvas);
        SizeChanged += (_, _) => RequestRender();
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
        PointerCanceled += OnReleased;
        PointerWheelChanged += OnWheel;
        DoubleTapped += (_, e) => { };
        KeyDown += OnKeyDown;
        CharacterReceived += OnCharacter;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, "Slide");
    }

    public event Action? StateChanged;
    public DeckState State => _state;

    /// <summary>Re-reads engine state and re-renders the slide (after any command).</summary>
    public void Refresh()
    {
        _state = _engine.State;
        StateChanged?.Invoke();
        RequestRender();
    }

    public void SetZoom(float zoom) { _zoom = Math.Clamp(zoom, 0.25f, 6f); if (_zoom <= 1.001f) _pan = Vector2.Zero; RequestRender(); }
    public float Zoom => _zoom;

    // ---- Geometry: slide points ↔ canvas DIPs ---------------------------------------------------

    private (float Scale, Vector2 Origin) Fit()
    {
        double sw = Math.Max(1, _state.SlideWidth), sh = Math.Max(1, _state.SlideHeight);
        float pad = 28;
        float k = (float)Math.Min((ActualWidth - 2 * pad) / sw, (ActualHeight - 2 * pad) / sh) * _zoom;
        k = Math.Max(0.01f, k);
        var size = new Vector2((float)(sw * k), (float)(sh * k));
        var origin = new Vector2((float)ActualWidth, (float)ActualHeight) / 2 - size / 2 + _pan;
        return (k, origin);
    }

    private Vector2 ToSlide(Vector2 dip) { var (k, o) = Fit(); return (dip - o) / k; }

    // ---- Rendering ----------------------------------------------------------------------------

    private void RequestRender()
    {
        if (_renderQueued) return;
        _renderQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { _renderQueued = false; _ = RenderAsync(); });
    }

    private async Task RenderAsync()
    {
        if (!_state.Open || ActualWidth < 2 || !_canvas.ReadyToDraw) { _canvas.Invalidate(); return; }
        int gen = ++_renderGen;
        var (k, _) = Fit();
        float raster = (float)(XamlRoot?.RasterizationScale ?? 1);
        int w = Math.Clamp((int)(_state.SlideWidth * k * raster), 16, 4096);
        int h = Math.Clamp((int)(w * _state.SlideHeight / Math.Max(1, _state.SlideWidth)), 9, 4096);
        int index = _state.Slide;
        using var snap = _engine.Snapshot();
        if (snap is null) return;
        var device = _canvas.Device;
        byte[]? px = await Task.Run(() => snap.Render(index, w, h, edit: true, threads: Math.Min(4, Environment.ProcessorCount)));
        if (px is null || gen != _renderGen) return;
        var bmp = CanvasBitmap.CreateFromBytes(device, px, w, h, DirectXPixelFormat.R8G8B8A8UIntNormalized, 96 * raster);
        _slide?.Dispose();
        _slide = bmp;
        _slideIndex = index;
        _rendered = (w, h);
        _canvas.Invalidate();
    }

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var ds = args.DrawingSession;
        if (!_state.Open) return;
        var (k, o) = Fit();
        var rect = new Windows.Foundation.Rect(o.X, o.Y, _state.SlideWidth * k, _state.SlideHeight * k);
        ds.FillRectangle(new Windows.Foundation.Rect(rect.X - 0.5, rect.Y + 1.5, rect.Width + 1, rect.Height + 1), Windows.UI.Color.FromArgb(30, 0, 0, 0));
        if (_slide is not null) ds.DrawImage(_slide, rect, _slide.Bounds, 1f, _slideIndex == _state.Slide ? CanvasImageInterpolation.HighQualityCubic : CanvasImageInterpolation.Linear);
        else ds.FillRectangle(rect, Colors.White);

        // Selection boxes, handles and caret (slide points → DIPs).
        foreach (var b in _state.Selection)
        {
            var c = o + new Vector2((float)(b.X + b.W / 2), (float)(b.Y + b.H / 2)) * k;
            var old = ds.Transform;
            ds.Transform = Matrix3x2.CreateRotation((float)(b.Rot * Math.PI / 180), c) * old;
            float x = o.X + (float)b.X * k, y = o.Y + (float)b.Y * k, w = (float)b.W * k, h = (float)b.H * k;
            ds.DrawRectangle(x, y, w, h, Theme.Accent, 1.5f);
            if (!b.Locked && _state.EditingText is null)
            {
                foreach (var p in new[] { new Vector2(x, y), new(x + w / 2, y), new(x + w, y), new(x + w, y + h / 2), new(x + w, y + h), new(x + w / 2, y + h), new(x, y + h), new(x, y + h / 2) })
                {
                    ds.FillCircle(p, 5, Colors.White);
                    ds.DrawCircle(p, 5, Theme.Accent, 1.5f);
                }
                var rot = new Vector2(x + w / 2, y - 22);
                ds.DrawLine(new Vector2(x + w / 2, y), rot, Theme.Accent, 1);
                ds.FillCircle(rot, 5, Colors.White);
                ds.DrawCircle(rot, 5, Theme.Accent, 1.5f);
            }
            ds.Transform = old;
        }
        if (_state.Caret is { Length: 4 } cr && FocusState != FocusState.Unfocused)
            ds.DrawLine(o + new Vector2((float)cr[0], (float)cr[1]) * k, o + new Vector2((float)cr[2], (float)cr[3]) * k, Colors.Black, 1.5f);
    }

    // ---- Input -----------------------------------------------------------------------------------

    private static KeyMods Mods(VirtualKeyModifiers m) =>
        (m.HasFlag(VirtualKeyModifiers.Shift) ? KeyMods.Shift : 0) | (m.HasFlag(VirtualKeyModifiers.Menu) ? KeyMods.Alt : 0) | (m.HasFlag(VirtualKeyModifiers.Control) ? KeyMods.Ctrl : 0);

    private double Tolerance(PointerDeviceType t) => (t == PointerDeviceType.Touch ? 14 : t == PointerDeviceType.Pen ? 7 : 4) / Fit().Scale;

    private void Send(PointerPhase phase, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(this);
        var p = ToSlide(new Vector2((float)pt.Position.X, (float)pt.Position.Y));
        float? pressure = e.Pointer.PointerDeviceType == PointerDeviceType.Pen ? pt.Properties.Pressure : null;
        _engine.Pointer(phase, p.X, p.Y, Mods(e.KeyModifiers), Tolerance(e.Pointer.PointerDeviceType), pressure);
        Refresh();
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        Focus(FocusState.Pointer);
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed) { Send(PointerPhase.ContextClick, e); ContextRequested?.Invoke(e.GetCurrentPoint(this).Position); return; }
        CapturePointer(e.Pointer);
        _activePointer = e.Pointer.PointerId;
        Send(PointerPhase.Down, e);
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_activePointer == e.Pointer.PointerId) Send(PointerPhase.Drag, e);
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_activePointer != e.Pointer.PointerId) return;
        _activePointer = null;
        Send(PointerPhase.Up, e);
        ReleasePointerCapture(e.Pointer);
    }

    public event Action<Windows.Foundation.Point>? ContextRequested;

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(this).Properties;
        if (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control)) SetZoom(_zoom * MathF.Pow(1.0015f, p.MouseWheelDelta));
        else if (_zoom > 1.001f) { _pan += p.IsHorizontalMouseWheel ? new Vector2(-p.MouseWheelDelta / 2f, 0) : new Vector2(0, p.MouseWheelDelta / 2f); _canvas.Invalidate(); }
        e.Handled = true;
    }

    /// <summary>Keys DeckCraft understands (its key names follow the web KeyboardEvent.key convention).</summary>
    private static string? KeyName(VirtualKey k) => k switch
    {
        VirtualKey.Left => "ArrowLeft", VirtualKey.Right => "ArrowRight", VirtualKey.Up => "ArrowUp", VirtualKey.Down => "ArrowDown",
        VirtualKey.Enter => "Enter", VirtualKey.Back => "Backspace", VirtualKey.Delete => "Delete", VirtualKey.Tab => "Tab",
        VirtualKey.Escape => "Escape", VirtualKey.Home => "Home", VirtualKey.End => "End", VirtualKey.PageUp => "PageUp", VirtualKey.PageDown => "PageDown",
        >= VirtualKey.A and <= VirtualKey.Z => ((char)('a' + (k - VirtualKey.A))).ToString(),
        >= VirtualKey.Number0 and <= VirtualKey.Number9 => ((char)('0' + (k - VirtualKey.Number0))).ToString(),
        >= VirtualKey.F1 and <= VirtualKey.F12 => $"F{k - VirtualKey.F1 + 1}",
        _ => null,
    };

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var mods = Mods(Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down) ? VirtualKeyModifiers.Control : VirtualKeyModifiers.None)
                   | (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down) ? KeyMods.Shift : 0);
        var name = KeyName(e.Key);
        if (name is null) return;
        // Plain letters while editing text arrive as characters (CharacterReceived), not keys.
        bool plainChar = name.Length == 1 && (mods & KeyMods.Ctrl) == 0;
        if (plainChar) return;
        _engine.Key(name, mods);
        Refresh();
        e.Handled = true;
    }

    private void OnCharacter(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (_state.EditingText is null && _state.Selection.Count == 0) return;
        if (char.IsControl(e.Character)) return;
        _engine.TypeText(e.Character.ToString());
        Refresh();
        e.Handled = true;
    }

    public void Dispose()
    {
        _slide?.Dispose();
        _slide = null;
    }
}
