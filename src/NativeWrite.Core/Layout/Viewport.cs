using System.Numerics;
using NativeWrite.Core.Geometry;

namespace NativeWrite.Core.Layout;

/// <summary>
/// Maps world millimetres to screen DIPs. Zoom 1.0 = true physical size on a 96-DPI-normalised
/// display. Purely a view transform: never mutates document content.
/// </summary>
public sealed class Viewport
{
    public const float MinZoom = 0.2f;
    public const float MaxZoom = 8f;

    public float Zoom { get; private set; } = 1f;
    /// <summary>World coordinate shown at the screen's top-left corner.</summary>
    public Vector2 Offset { get; private set; }
    /// <summary>Viewport size in DIPs.</summary>
    public Vector2 Size { get; private set; } = new(800, 600);

    /// <summary>DIPs per millimetre at the current zoom.</summary>
    public float Scale => Units.DipPerMm * Zoom;

    public event Action? Changed;

    public Matrix3x2 WorldToScreenMatrix => Matrix3x2.CreateTranslation(-Offset) * Matrix3x2.CreateScale(Scale);

    public Vector2 ScreenToWorld(Vector2 s) => Offset + s / Scale;
    public Vector2 WorldToScreen(Vector2 w) => (w - Offset) * Scale;
    public RectF WorldToScreen(RectF r) => new((r.X - Offset.X) * Scale, (r.Y - Offset.Y) * Scale, r.Width * Scale, r.Height * Scale);
    public RectF VisibleWorld => new(Offset.X, Offset.Y, Size.X / Scale, Size.Y / Scale);

    public void SetSize(Vector2 sizeDip)
    {
        if (sizeDip.X < 1 || sizeDip.Y < 1 || sizeDip == Size) return;
        // Keep the centre stable on resize / rotation.
        var centre = ScreenToWorld(Size / 2);
        Size = sizeDip;
        Offset = centre - Size / 2 / Scale;
        Changed?.Invoke();
    }

    public void Set(float zoom, Vector2 offset)
    {
        Zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        Offset = offset;
        Changed?.Invoke();
    }

    public void PanByScreen(Vector2 deltaDip)
    {
        if (deltaDip == Vector2.Zero) return;
        Offset -= deltaDip / Scale;
        Changed?.Invoke();
    }

    /// <summary>Zooms keeping the world point under <paramref name="focalDip"/> fixed (pinch anchor).</summary>
    public void ZoomAt(Vector2 focalDip, float factor)
    {
        var anchor = ScreenToWorld(focalDip);
        Zoom = Math.Clamp(Zoom * factor, MinZoom, MaxZoom);
        Offset = anchor - focalDip / Scale;
        Changed?.Invoke();
    }

    /// <summary>Combined two-finger transform: zoom about the previous centroid then translate.</summary>
    public void Manipulate(Vector2 previousCentroid, Vector2 centroid, float scaleFactor)
    {
        var anchor = ScreenToWorld(previousCentroid);
        Zoom = Math.Clamp(Zoom * scaleFactor, MinZoom, MaxZoom);
        Offset = anchor - centroid / Scale;
        Changed?.Invoke();
    }

    public void FitWidth(RectF page, float paddingDip = 24)
    {
        Zoom = Math.Clamp((Size.X - 2 * paddingDip) / (page.Width * Units.DipPerMm), MinZoom, MaxZoom);
        Offset = new Vector2(page.Center.X - Size.X / 2 / Scale, page.Y - paddingDip / Scale);
        Changed?.Invoke();
    }

    public void FitPage(RectF page, float paddingDip = 24)
    {
        float zx = (Size.X - 2 * paddingDip) / (page.Width * Units.DipPerMm);
        float zy = (Size.Y - 2 * paddingDip) / (page.Height * Units.DipPerMm);
        Zoom = Math.Clamp(MathF.Min(zx, zy), MinZoom, MaxZoom);
        Offset = page.Center - Size / 2 / Scale;
        Changed?.Invoke();
    }

    /// <summary>Scrolls so the page's leading edge is visible, keeping zoom.</summary>
    public void ScrollTo(RectF page, bool vertical, float paddingDip = 16)
    {
        Offset = vertical
            ? new Vector2(Offset.X, page.Y - paddingDip / Scale)
            : new Vector2(page.Center.X - Size.X / 2 / Scale, Offset.Y);
        Changed?.Invoke();
    }

    /// <summary>
    /// Keeps content reachable: centres it on an axis where it is smaller than the view,
    /// otherwise clamps so at most <paramref name="overscrollMm"/> of workspace shows past it.
    /// Returns true if the offset changed (used to stop inertia at the edges).
    /// </summary>
    public bool Clamp(RectF content, float overscrollMm = PageLayout.Margin)
    {
        var vis = VisibleWorld;
        var o = Offset;
        o.X = ClampAxis(o.X, vis.Width, content.Left - overscrollMm, content.Right + overscrollMm);
        o.Y = ClampAxis(o.Y, vis.Height, content.Top - overscrollMm, content.Bottom + overscrollMm);
        if (o == Offset) return false;
        Offset = o;
        Changed?.Invoke();
        return true;
    }

    private static float ClampAxis(float offset, float view, float min, float max)
    {
        float extent = max - min;
        if (extent <= view) return min - (view - extent) / 2;
        return Math.Clamp(offset, min, max - view);
    }
}
