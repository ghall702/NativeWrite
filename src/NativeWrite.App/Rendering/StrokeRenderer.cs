using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using NativeWrite.Core.Ink;

namespace NativeWrite.App.Rendering;

/// <summary>Converts stroke outlines into cached Win2D geometry and draws them.</summary>
internal static class StrokeRenderer
{
    private sealed class Cached(CanvasDevice device, int version, CanvasGeometry geometry)
    {
        public readonly CanvasDevice Device = device;
        public readonly int Version = version;
        public readonly CanvasGeometry Geometry = geometry;
    }

    public static CanvasGeometry Geometry(CanvasDevice device, Stroke s)
    {
        var outline = s.Outline;
        if (s.RenderCache is Cached c && c.Device == device && c.Version == outline.SettingsVersion) return c.Geometry;
        var g = Build(device, outline.Polygon);
        s.RenderCache = new Cached(device, outline.SettingsVersion, g);
        return g;
    }

    /// <summary>Non-zero winding fill: overlapping parts of one stroke are painted exactly once.</summary>
    public static CanvasGeometry Build(ICanvasResourceCreator rc, Vector2[] polygon)
    {
        using var pb = new CanvasPathBuilder(rc);
        pb.SetFilledRegionDetermination(CanvasFilledRegionDetermination.Winding);
        pb.BeginFigure(polygon[0]);
        for (int i = 1; i < polygon.Length; i++) pb.AddLine(polygon[i]);
        pb.EndFigure(CanvasFigureLoop.Closed);
        return CanvasGeometry.CreatePath(pb);
    }

    public static Windows.UI.Color ColorFor(StrokeStyle style, float opacity)
    {
        var c = style.Color.ToColor();
        c.A = (byte)Math.Clamp(c.A * opacity, 0, 255);
        return c;
    }

    public static void Draw(CanvasDrawingSession ds, CanvasDevice device, Stroke s)
    {
        var o = s.Outline;
        if (o.Polygon.Length < 3) return;
        ds.FillGeometry(Geometry(device, s), ColorFor(s.Style, o.Opacity));
    }

    /// <summary>Draws an in-progress stroke (geometry is rebuilt each frame and disposed).</summary>
    public static void DrawLive(CanvasDrawingSession ds, ICanvasResourceCreator rc, ReadOnlySpan<InkPoint> pts, StrokeStyle style, bool hasPressure)
    {
        if (pts.Length == 0) return;
        var o = StrokeGeometryBuilder.Build(pts, style, hasPressure, simplify: false);
        if (o.Polygon.Length < 3) return;
        using var g = Build(rc, o.Polygon);
        ds.FillGeometry(g, ColorFor(style, o.Opacity));
    }
}
