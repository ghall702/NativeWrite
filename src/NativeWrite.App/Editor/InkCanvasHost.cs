using System.Diagnostics;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NativeWrite.Core.Diagnostics;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Input;
using NativeWrite.App.Rendering;
using Windows.Graphics.DirectX;

namespace NativeWrite.App.Editor;

/// <summary>
/// The writing surface: one opaque <see cref="CanvasSwapChainPanel"/> composed from two layers.
///   • dry layer  – an offscreen bitmap with the cached pages, re-rendered only when the view or
///                  document changes (at most once per frame, on CompositionTarget.Rendering),
///   • wet layer  – in-progress ink drawn over it, presented directly from the pointer handler
///                  (no wait for the XAML frame) for minimal latency.
/// Composing both into a single swap chain (instead of a CanvasControl under a transparent swap
/// chain) avoids relying on XAML/DirectComposition blending of two GPU surfaces: on a Surface Pro
/// the stacked version showed live ink but never the page underneath. Copying the dry bitmap is
/// one GPU blit per present, so the pointer path stays cheap.
/// Pointer input (with coalesced intermediate samples) is normalised and fed to the router.
/// </summary>
public sealed partial class InkCanvasHost : Grid, IEditorSurface
{
    private readonly CanvasSwapChainPanel _panel;
    private CanvasDevice _device;
    private CanvasSwapChain? _chain;
    private CanvasRenderTarget? _dryTarget;
    private bool _dryDirty = true;
    private bool _frameScheduled;
    private bool _inFrame;
    private readonly DocumentRenderer _renderer;
    private readonly ImageCache _images;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _settleTimer;
    private bool _wetDirty;
    private bool _animating;
    private TimeSpan _lastTick;
    private bool _firstFrame = true;
    private readonly Stopwatch _frameClock = Stopwatch.StartNew();
    private double _lastFrameMs;
    private Windows.UI.Color _workspace = Theme.Workspace;

    public InkCanvasHost(EditorSession session, NativeWrite.Core.Settings.AppPreferences prefs)
    {
        Background = new SolidColorBrush(Theme.Workspace);
        ManipulationMode = ManipulationModes.None; // raw pointers: we do our own gestures
        IsTabStop = true;
        AllowFocusOnInteraction = true;
        // The editor's keyboard shortcuts must not pop up "Ctrl+Z" tooltips while the pen hovers.
        KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;

        _device = CanvasDevice.GetSharedDevice();
        _images = new ImageCache(id => session.File?.GetAsset(id)?.Data, DispatcherQueue);
        _renderer = new DocumentRenderer(_images);
        _images.Loaded += _ => { _renderer.InvalidateAll(); InvalidateDry(); };

        _panel = new CanvasSwapChainPanel { IsHitTestVisible = false };
        Children.Add(_panel);

        Controller = new EditorController(session, prefs, _renderer, this) { ImageCacheRef = _images };

        _settleTimer = DispatcherQueue.CreateTimer();
        _settleTimer.Interval = TimeSpan.FromMilliseconds(140);
        _settleTimer.IsRepeating = false;
        _settleTimer.Tick += (_, _) => Controller.Settle();

        SizeChanged += (_, e) =>
        {
            _renderer.Viewport.SetSize(new Vector2((float)e.NewSize.Width, (float)e.NewSize.Height));
            if (e.PreviousSize.Width == 0) Controller.FitInitialView();
            ResizeSurfaces();
        };
        Loaded += (_, _) =>
        {
            XamlRoot.Changed += OnXamlRootChanged;
            ResizeSurfaces();
        };
        Unloaded += (_, _) =>
        {
            StopAnimation();
            if (XamlRoot is not null) XamlRoot.Changed -= OnXamlRootChanged;
            if (_frameScheduled) { _frameScheduled = false; CompositionTarget.Rendering -= OnFrame; }
        };

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCanceled += OnPointerCanceled;
        PointerCaptureLost += OnPointerCanceled;
        PointerExited += OnPointerExited;
        PointerWheelChanged += OnWheel;
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        _renderer.InvalidateAll();
        ResizeSurfaces();
    }

    public EditorController Controller { get; }

    /// <summary>External page backgrounds (PDF pages, slides). Set before the first frame.</summary>
    public IPageBackgroundProvider? Backgrounds
    {
        get => _renderer.Backgrounds;
        set
        {
            if (_renderer.Backgrounds is { } old) old.Updated -= OnBackgroundUpdated;
            _renderer.Backgrounds = value;
            if (value is not null) value.Updated += OnBackgroundUpdated;
            _renderer.InvalidateAll();
            InvalidateDry();
        }
    }

    private void OnBackgroundUpdated(NativeWrite.Core.Document.Page? page)
    {
        if (page is null) _renderer.InvalidateAll(); else _renderer.InvalidatePage(page.Id);
        InvalidateDry();
    }

    /// <summary>Workspace colour behind pages (black in slide shows).</summary>
    public Windows.UI.Color WorkspaceColor
    {
        get => _workspace;
        set { _workspace = value; _renderer.WorkspaceColor = value; Background = new SolidColorBrush(value); InvalidateDry(); }
    }

    public bool PageShadows { get => _renderer.PageShadows; set { _renderer.PageShadows = value; InvalidateDry(); } }

    /// <summary>Current viewport scale (DIPs per mm) — for prefetch sizing.</summary>
    public float PixelsPerMm => _renderer.Viewport.Scale * RasterScale;
    public CanvasDevice? Device => _device;
    internal ImageCache Images => _images;
    public event Action<int, int>? PageChanged;
    public event Action<RectF, SelectionInfo>? SelectionMenuRequested;
    public event Action? SelectionMenuDismissed;
    public event Action<Vector2>? PasteMenuRequested;

    private float RasterScale => (float)(XamlRoot?.RasterizationScale ?? 1.0);

    // ---- Layers ----------------------------------------------------------------------------

    private void ResizeSurfaces()
    {
        float w = (float)ActualWidth, h = (float)ActualHeight;
        if (w < 1 || h < 1 || XamlRoot is null) return;
        float dpi = 96f * RasterScale;
        try
        {
            if (_chain is null)
            {
                _chain = new CanvasSwapChain(_device, w, h, dpi, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, CanvasAlphaMode.Ignore);
                _panel.SwapChain = _chain;
            }
            else _chain.ResizeBuffers(w, h, dpi);
            _dryTarget?.Dispose();
            _dryTarget = new CanvasRenderTarget(_device, w, h, dpi);
        }
        catch (Exception ex) when (_device.IsDeviceLost(ex.HResult))
        {
            RecoverDevice();
            return;
        }
        Services.Log.Info($"Writing surface {w:0}x{h:0} DIP at {RasterScale:0.##}x");
        InvalidateDry();
    }

    /// <summary>Recreates GPU resources after a driver reset / device removal.</summary>
    private void RecoverDevice()
    {
        Services.Log.Info("GPU device lost — recreating the writing surface");
        _renderer.Dispose();
        _images.Clear();
        _dryTarget?.Dispose(); _dryTarget = null;
        _chain?.Dispose(); _chain = null;
        _panel.SwapChain = null;
        try { _device.RaiseDeviceLost(); } catch { }
        _device = CanvasDevice.GetSharedDevice();
        DispatcherQueue.TryEnqueue(ResizeSurfaces);
    }

    public void InvalidateDry()
    {
        _dryDirty = true;
        if (_frameScheduled) return;
        _frameScheduled = true;
        CompositionTarget.Rendering += OnFrame; // only subscribed while a frame is pending (idle = no loop)
    }

    private void OnFrame(object? sender, object e)
    {
        CompositionTarget.Rendering -= OnFrame;
        _frameScheduled = false;
        _inFrame = true;
        try { if (_dryDirty) RenderDry(); }
        finally { _inFrame = false; }
        PresentWet();
    }

    private void RenderDry()
    {
        if (_dryTarget is null) return;
        _dryDirty = false;
        var now = _frameClock.Elapsed.TotalMilliseconds;
        if (_lastFrameMs > 0 && now - _lastFrameMs < 100) PerfStats.FrameMs.Add(now - _lastFrameMs);
        _lastFrameMs = now;
        try
        {
            using (var ds = _dryTarget.CreateDrawingSession())
                _renderer.Draw(ds, _device, RasterScale);
        }
        catch (Exception ex) when (_device.IsDeviceLost(ex.HResult))
        {
            RecoverDevice();
            return;
        }
        catch (Exception ex)
        {
            Services.Log.Error("Drawing the page layer failed", ex);
            return;
        }
        if (_firstFrame)
        {
            _firstFrame = false;
            PerfStats.StartupToFirstFrameMs = Program.StartupClock.Elapsed.TotalMilliseconds;
            var r = _renderer.Layout.Count > 0 ? _renderer.Viewport.WorldToScreen(_renderer.Layout.PageRects[0]) : default;
            Services.Log.Info($"First document frame after {PerfStats.StartupToFirstFrameMs:0} ms (page 1 on screen at {r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0} DIP, zoom {_renderer.Viewport.Zoom:0.00})");
        }
        if (_renderer.NeedsAnotherFrame) InvalidateDry();
        // Hand-off: committed strokes leave the wet layer in the same present that shows them dry.
        else Controller.DryFramePresented();
    }

    /// <summary>Composes the dry bitmap and the wet layer and presents immediately (called from pointer handlers).</summary>
    private void PresentWet()
    {
        _wetDirty = false;
        if (_chain is null || _dryTarget is null) return;
        try
        {
            using (var ds = _chain.CreateDrawingSession(_workspace))
            {
                ds.DrawImage(_dryTarget, 0, 0);
                Controller.DrawWet(ds, _device);
            }
            _chain.Present(0);
        }
        catch (Exception ex) when (_device.IsDeviceLost(ex.HResult))
        {
            RecoverDevice();
        }
    }

    public void InvalidateWet()
    {
        // Coalesce multiple requests within one input dispatch; a frame in progress presents anyway.
        if (_wetDirty || _inFrame) return;
        _wetDirty = true;
        PresentWet();
    }

    public void StartAnimation()
    {
        if (_animating) return;
        _animating = true;
        _lastTick = TimeSpan.Zero;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopAnimation()
    {
        if (!_animating) return;
        _animating = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, object e)
    {
        var t = ((RenderingEventArgs)e).RenderingTime;
        float dt = _lastTick == TimeSpan.Zero ? 1 / 60f : (float)(t - _lastTick).TotalSeconds;
        _lastTick = t;
        if (dt <= 0) return;
        if (!Controller.Tick(dt)) StopAnimation();
    }

    public void ScheduleSettle()
    {
        _settleTimer.Stop();
        _settleTimer.Start();
    }

    public void ShowSelectionMenu(RectF screenBounds, SelectionInfo info) => SelectionMenuRequested?.Invoke(screenBounds, info);
    public void HideSelectionMenu() => SelectionMenuDismissed?.Invoke();
    public void ShowPasteMenu(Vector2 screen) => PasteMenuRequested?.Invoke(screen);
    public void ViewChanged(int currentPage, int pageCount) => PageChanged?.Invoke(currentPage, pageCount);

    // ---- Input -----------------------------------------------------------------------------

    private static PointerKind KindOf(PointerDeviceType t) => t switch
    {
        PointerDeviceType.Pen => PointerKind.Pen,
        PointerDeviceType.Touch => PointerKind.Touch,
        _ => PointerKind.Mouse, // mouse and precision touchpad clicks
    };

    private PointerInputEvent Build(PointerRoutedEventArgs e, PointerAction action, bool includeHistory)
    {
        var kind = KindOf(e.Pointer.PointerDeviceType);
        var current = e.GetCurrentPoint(this);
        PointerSample[] samples;
        if (includeHistory)
        {
            // Coalesced high-frequency digitiser samples since the last event (newest first).
            var pts = e.GetIntermediatePoints(this);
            samples = new PointerSample[Math.Max(1, pts.Count)];
            if (pts.Count == 0) samples[0] = ToSample(current, kind);
            else for (int i = 0; i < pts.Count; i++) samples[pts.Count - 1 - i] = ToSample(pts[i], kind);
        }
        else samples = new[] { ToSample(current, kind) };

        var props = current.Properties;
        float contact = 0;
        if (kind == PointerKind.Touch)
        {
            var r = props.ContactRect;
            contact = (float)Math.Max(r.Width, r.Height);
        }
        return new PointerInputEvent
        {
            PointerId = e.Pointer.PointerId,
            Kind = kind,
            Action = action,
            Samples = samples,
            IsEraser = props.IsEraser || props.IsInverted,
            IsBarrelButtonPressed = props.IsBarrelButtonPressed,
            IsLeftButton = props.IsLeftButtonPressed || (kind == PointerKind.Mouse && action == PointerAction.Up),
            IsRightButton = props.IsRightButtonPressed,
            IsMiddleButton = props.IsMiddleButtonPressed,
            ContactSizeDip = contact,
            TouchConfident = kind != PointerKind.Touch || props.TouchConfidence,
        };
    }

    private static PointerSample ToSample(PointerPoint p, PointerKind kind)
    {
        var pr = p.Properties;
        // Only pens report real pressure; touch/mouse report a constant that must not be used.
        float pressure = kind == PointerKind.Pen ? pr.Pressure : float.NaN;
        return new PointerSample(new Vector2((float)p.Position.X, (float)p.Position.Y), pressure, pr.XTilt, pr.YTilt, p.Timestamp);
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        CapturePointer(e.Pointer);
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) Focus(FocusState.Pointer);
        Controller.Router.Process(Build(e, PointerAction.Down, includeHistory: false));
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var action = e.Pointer.IsInContact ? PointerAction.Move : PointerAction.Hover;
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !e.Pointer.IsInContact) action = PointerAction.Move;
        Controller.Router.Process(Build(e, action, includeHistory: e.Pointer.IsInContact));
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        Controller.Router.Process(Build(e, PointerAction.Up, includeHistory: true));
        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        Controller.Router.Process(Build(e, PointerAction.Cancel, includeHistory: false));
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!e.Pointer.IsInContact) Controller.Router.Process(Build(e, PointerAction.Leave, includeHistory: false));
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(this);
        var mods = e.KeyModifiers;
        Controller.Router.ProcessWheel(new Vector2((float)p.Position.X, (float)p.Position.Y), p.Properties.MouseWheelDelta,
            p.Properties.IsHorizontalMouseWheel, mods.HasFlag(Windows.System.VirtualKeyModifiers.Control), mods.HasFlag(Windows.System.VirtualKeyModifiers.Shift));
        e.Handled = true;
    }
}
