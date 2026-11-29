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
/// The writing surface. Two GPU layers:
///   • dry layer  – CanvasControl drawing cached pages (redrawn only when the view/doc changes),
///   • wet layer  – CanvasSwapChainPanel with in-progress ink, drawn and presented directly
///                  from the pointer handler (no wait for the XAML frame) for minimal latency.
/// Pointer input (with coalesced intermediate samples) is normalised and fed to the router.
/// </summary>
public sealed partial class InkCanvasHost : Grid, IEditorSurface
{
    private readonly CanvasControl _dry;
    private readonly CanvasSwapChainPanel _wetPanel;
    private CanvasSwapChain? _wetChain;
    private readonly DocumentRenderer _renderer;
    private readonly ImageCache _images;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _settleTimer;
    private bool _wetDirty;
    private bool _animating;
    private TimeSpan _lastTick;
    private bool _firstFrame = true;
    private readonly Stopwatch _frameClock = Stopwatch.StartNew();
    private double _lastFrameMs;

    public InkCanvasHost(EditorSession session, NativeWrite.Core.Settings.AppPreferences prefs)
    {
        Background = new SolidColorBrush(Theme.Workspace);
        ManipulationMode = ManipulationModes.None; // raw pointers: we do our own gestures
        IsTabStop = true;
        AllowFocusOnInteraction = true;

        _images = new ImageCache(id => session.File?.GetAsset(id)?.Data, DispatcherQueue);
        _renderer = new DocumentRenderer(_images);
        _images.Loaded += _ => { _renderer.InvalidateAll(); InvalidateDry(); };

        _dry = new CanvasControl { ClearColor = Theme.Workspace, UseSharedDevice = true };
        _dry.Draw += OnDryDraw;
        _dry.CreateResources += (s, e) =>
        {
            if (e.Reason != CanvasCreateResourcesReason.FirstTime) { _renderer.Dispose(); _images.Clear(); }
            CreateWetChain();
        };
        _wetPanel = new CanvasSwapChainPanel { IsHitTestVisible = false };
        Children.Add(_dry);
        Children.Add(_wetPanel);

        Controller = new EditorController(session, prefs, _renderer, this) { ImageCacheRef = _images };

        _settleTimer = DispatcherQueue.CreateTimer();
        _settleTimer.Interval = TimeSpan.FromMilliseconds(140);
        _settleTimer.IsRepeating = false;
        _settleTimer.Tick += (_, _) => Controller.Settle();

        SizeChanged += (_, e) =>
        {
            _renderer.Viewport.SetSize(new Vector2((float)e.NewSize.Width, (float)e.NewSize.Height));
            if (e.PreviousSize.Width == 0) Controller.FitInitialView();
            ResizeWetChain();
            InvalidateDry();
        };
        Loaded += (_, _) =>
        {
            XamlRoot.Changed += (_, _) => { ResizeWetChain(); _renderer.InvalidateAll(); InvalidateDry(); };
        };
        Unloaded += (_, _) => StopAnimation();

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCanceled += OnPointerCanceled;
        PointerCaptureLost += OnPointerCanceled;
        PointerExited += OnPointerExited;
        PointerWheelChanged += OnWheel;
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
        get => _renderer.WorkspaceColor;
        set { _renderer.WorkspaceColor = value; _dry.ClearColor = value; Background = new SolidColorBrush(value); InvalidateDry(); }
    }

    public bool PageShadows { get => _renderer.PageShadows; set { _renderer.PageShadows = value; InvalidateDry(); } }

    /// <summary>Current viewport scale (DIPs per mm) — for prefetch sizing.</summary>
    public float PixelsPerMm => _renderer.Viewport.Scale * RasterScale;
    public CanvasDevice? Device => _dry.ReadyToDraw ? _dry.Device : null;
    internal ImageCache Images => _images;
    public event Action<int, int>? PageChanged;
    public event Action<RectF, SelectionInfo>? SelectionMenuRequested;
    public event Action? SelectionMenuDismissed;
    public event Action<Vector2>? PasteMenuRequested;

    private float RasterScale => (float)(XamlRoot?.RasterizationScale ?? 1.0);

    // ---- Layers ----------------------------------------------------------------------------

    private void OnDryDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var now = _frameClock.Elapsed.TotalMilliseconds;
        if (_lastFrameMs > 0 && now - _lastFrameMs < 100) PerfStats.FrameMs.Add(now - _lastFrameMs);
        _lastFrameMs = now;

        if (_wetChain is null) CreateWetChain();
        _renderer.Draw(args.DrawingSession, sender.Device, RasterScale);
        if (_renderer.NeedsAnotherFrame) sender.Invalidate();
        if (_firstFrame)
        {
            _firstFrame = false;
            PerfStats.StartupToFirstFrameMs = Program.StartupClock.Elapsed.TotalMilliseconds;
            Services.Log.Info($"First document frame after {PerfStats.StartupToFirstFrameMs:0} ms");
        }
        // Hand-off: committed strokes leave the wet layer only after the dry layer has them.
        if (!_renderer.NeedsAnotherFrame)
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Controller.DryFramePresented);
    }

    private void CreateWetChain()
    {
        if (ActualWidth < 1 || ActualHeight < 1 || _dry.Device is null) return;
        var device = _dry.Device;
        _wetChain?.Dispose();
        _wetChain = new CanvasSwapChain(device, (float)ActualWidth, (float)ActualHeight, 96f * RasterScale,
            DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, CanvasAlphaMode.Premultiplied);
        _wetPanel.SwapChain = _wetChain;
        PresentWet();
    }

    private void ResizeWetChain()
    {
        if (ActualWidth < 1 || ActualHeight < 1) return;
        if (_wetChain is null) { if (_dry.ReadyToDraw) CreateWetChain(); return; }
        try
        {
            _wetChain.ResizeBuffers((float)ActualWidth, (float)ActualHeight, 96f * RasterScale);
            PresentWet();
        }
        catch (Exception) { CreateWetChain(); }
    }

    /// <summary>Draws and presents the wet layer immediately (called from pointer handlers).</summary>
    private void PresentWet()
    {
        _wetDirty = false;
        if (_wetChain is null) return;
        try
        {
            using (var ds = _wetChain.CreateDrawingSession(Microsoft.UI.Colors.Transparent))
                Controller.DrawWet(ds, _wetChain.Device);
            _wetChain.Present(0);
        }
        catch (Exception ex) when (_wetChain.Device.IsDeviceLost(ex.HResult))
        {
            _wetChain.Device.RaiseDeviceLost();
        }
    }

    public void InvalidateDry() => _dry.Invalidate();

    public void InvalidateWet()
    {
        // Coalesce multiple requests within one input dispatch.
        if (_wetDirty) return;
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
