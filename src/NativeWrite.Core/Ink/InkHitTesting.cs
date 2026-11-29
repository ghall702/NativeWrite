using System.Numerics;
using NativeWrite.Core.Geometry;

namespace NativeWrite.Core.Ink;

public static class InkHitTesting
{
    /// <summary>True if a circle of the given radius touches the stroke body.</summary>
    public static bool HitsStroke(Stroke s, Vector2 center, float radius)
    {
        float reach = radius + s.Style.WidthMm * 0.5f * ToolBehavior.For(s.Style.Tool).MaxWidthFactor;
        if (!s.Bounds.Inflate(radius).Contains(center)) return false;
        var pts = s.Points;
        float r2 = reach * reach;
        if (pts.Length == 1) return Vector2.DistanceSquared(pts[0].Position, center) <= r2;
        for (int i = 1; i < pts.Length; i++)
            if (GeometryMath.DistanceSqToSegment(center, pts[i - 1].Position, pts[i].Position) <= r2) return true;
        return false;
    }

    /// <summary>True if the eraser path segment a→b (swept circle) touches the stroke.</summary>
    public static bool HitsStroke(Stroke s, Vector2 a, Vector2 b, float radius)
    {
        float len = Vector2.Distance(a, b);
        int steps = Math.Max(1, (int)MathF.Ceiling(len / MathF.Max(0.2f, radius * 0.5f)));
        for (int i = 0; i <= steps; i++)
            if (HitsStroke(s, Vector2.Lerp(a, b, i / (float)steps), radius)) return true;
        return false;
    }

    /// <summary>
    /// Area eraser: removes the parts of the stroke centre line inside the circle and returns
    /// the remaining pieces (possibly empty, possibly the original stroke if untouched).
    /// Boundary crossing points are inserted exactly so erased edges stay clean.
    /// </summary>
    public static IReadOnlyList<Stroke>? EraseArea(Stroke s, Vector2 center, float radius)
    {
        float reach = radius + s.Style.WidthMm * 0.5f;
        if (!s.Bounds.Inflate(radius).Contains(center)) return null;
        var pts = s.Points;
        float r2 = reach * reach;

        bool anyInside = false;
        for (int i = 0; i < pts.Length && !anyInside; i++)
            if (Vector2.DistanceSquared(pts[i].Position, center) <= r2) anyInside = true;
        if (!anyInside)
        {
            bool segHit = false;
            for (int i = 1; i < pts.Length && !segHit; i++)
                if (GeometryMath.DistanceSqToSegment(center, pts[i - 1].Position, pts[i].Position) <= r2) segHit = true;
            if (!segHit) return null;
        }

        var pieces = new List<Stroke>();
        var current = new List<InkPoint>();
        Span<float> ts = stackalloc float[2];
        bool prevInside = Vector2.DistanceSquared(pts[0].Position, center) <= r2;
        if (!prevInside) current.Add(pts[0]);

        for (int i = 1; i < pts.Length; i++)
        {
            var a = pts[i - 1]; var b = pts[i];
            int n = GeometryMath.SegmentCircleIntersections(a.Position, b.Position, center, reach, ts);
            if (n == 2 && ts[0] > ts[1]) (ts[0], ts[1]) = (ts[1], ts[0]);
            for (int k = 0; k < n; k++)
            {
                var ip = Lerp(a, b, ts[k]);
                if (!prevInside)
                {
                    current.Add(ip);
                    Flush(s, current, pieces);
                    prevInside = true;
                }
                else
                {
                    current.Add(ip);
                    prevInside = false;
                }
            }
            bool bInside = Vector2.DistanceSquared(b.Position, center) <= r2;
            // Resync in case of numerical edge cases.
            if (bInside != prevInside)
            {
                if (bInside) Flush(s, current, pieces);
                prevInside = bInside;
            }
            if (!bInside) current.Add(b);
        }
        Flush(s, current, pieces);
        return pieces;
    }

    private static void Flush(Stroke s, List<InkPoint> current, List<Stroke> pieces)
    {
        if (current.Count >= 2)
        {
            // Drop tiny fragments that would render as dots.
            float len = 0;
            for (int i = 1; i < current.Count; i++) len += Vector2.Distance(current[i - 1].Position, current[i].Position);
            if (len > s.Style.WidthMm * 0.25f) pieces.Add(s.WithPoints(current.ToArray()));
        }
        current.Clear();
    }

    private static InkPoint Lerp(InkPoint a, InkPoint b, float t) => new(
        a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t,
        a.Pressure + (b.Pressure - a.Pressure) * t,
        (sbyte)(a.TiltX + (b.TiltX - a.TiltX) * t), (sbyte)(a.TiltY + (b.TiltY - a.TiltY) * t),
        (uint)(a.TimeMs + (b.TimeMs - a.TimeMs) * t));

    /// <summary>Lasso rule: a stroke is selected when at least 60% of its samples are enclosed.</summary>
    public static bool IsInLasso(Stroke s, ReadOnlySpan<Vector2> lasso, RectF lassoBounds)
    {
        if (lasso.Length < 3 || !lassoBounds.Intersects(s.Bounds)) return false;
        var pts = s.Points;
        int step = Math.Max(1, pts.Length / 64);
        int inside = 0, total = 0;
        for (int i = 0; i < pts.Length; i += step)
        {
            total++;
            if (GeometryMath.PointInPolygon(lasso, pts[i].Position)) inside++;
        }
        return inside >= total * 0.6f;
    }
}
