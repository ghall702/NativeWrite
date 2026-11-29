using System.Numerics;
using System.Runtime.CompilerServices;

namespace NativeWrite.Core.Geometry;

/// <summary>Axis-aligned rectangle in floating point units (usually millimetres).</summary>
public readonly record struct RectF(float X, float Y, float Width, float Height)
{
    public static readonly RectF Empty = new(0, 0, 0, 0);

    public float Left => X;
    public float Top => Y;
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public Vector2 Center => new(X + Width / 2, Y + Height / 2);
    public Vector2 TopLeft => new(X, Y);
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public static RectF FromLTRB(float l, float t, float r, float b) => new(l, t, r - l, b - t);

    public static RectF FromPoints(ReadOnlySpan<Vector2> pts)
    {
        if (pts.Length == 0) return Empty;
        float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
        foreach (var p in pts)
        {
            if (p.X < l) l = p.X; if (p.X > r) r = p.X;
            if (p.Y < t) t = p.Y; if (p.Y > b) b = p.Y;
        }
        return FromLTRB(l, t, r, b);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Contains(Vector2 p) => p.X >= X && p.X <= Right && p.Y >= Y && p.Y <= Bottom;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Intersects(RectF o) => o.X <= Right && o.Right >= X && o.Y <= Bottom && o.Bottom >= Y;

    public RectF Inflate(float d) => new(X - d, Y - d, Width + 2 * d, Height + 2 * d);

    public RectF Union(RectF o)
    {
        if (IsEmpty && Width == 0 && Height == 0 && X == 0 && Y == 0) return o;
        return FromLTRB(MathF.Min(X, o.X), MathF.Min(Y, o.Y), MathF.Max(Right, o.Right), MathF.Max(Bottom, o.Bottom));
    }

    public RectF Offset(float dx, float dy) => new(X + dx, Y + dy, Width, Height);

    public RectF Transform(Matrix3x2 m)
    {
        Span<Vector2> c = stackalloc Vector2[4]
        {
            Vector2.Transform(new(X, Y), m), Vector2.Transform(new(Right, Y), m),
            Vector2.Transform(new(X, Bottom), m), Vector2.Transform(new(Right, Bottom), m),
        };
        return FromPoints(c);
    }

    /// <summary>Largest rectangle with the given aspect ratio that fits inside this one, centred.</summary>
    public RectF FitAspect(float aspectWidthOverHeight)
    {
        if (aspectWidthOverHeight <= 0) return this;
        float w = Width, h = w / aspectWidthOverHeight;
        if (h > Height) { h = Height; w = h * aspectWidthOverHeight; }
        return new(X + (Width - w) / 2, Y + (Height - h) / 2, w, h);
    }
}

/// <summary>Physical size in millimetres. Independent of screen DPI and zoom.</summary>
public readonly record struct SizeMm(float Width, float Height)
{
    public static readonly SizeMm A4Portrait = new(210f, 297f);
    public static readonly SizeMm A4Landscape = new(297f, 210f);
    [System.Text.Json.Serialization.JsonIgnore] public bool IsLandscape => Width > Height;
    [System.Text.Json.Serialization.JsonIgnore] public SizeMm Rotated => new(Height, Width);
    [System.Text.Json.Serialization.JsonIgnore] public float AspectRatio => Height == 0 ? 1 : Width / Height;
}

public static class Units
{
    public const float MmPerInch = 25.4f;
    /// <summary>Device independent pixels (1/96 inch) per millimetre.</summary>
    public const float DipPerMm = 96f / MmPerInch;
    /// <summary>PDF points (1/72 inch) per millimetre.</summary>
    public const float PtPerMm = 72f / MmPerInch;
}

public static class GeometryMath
{
    /// <summary>Squared distance from point p to segment ab.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float DistanceSqToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float len2 = ab.LengthSquared();
        if (len2 < 1e-12f) return Vector2.DistanceSquared(p, a);
        float t = Math.Clamp(Vector2.Dot(p - a, ab) / len2, 0f, 1f);
        return Vector2.DistanceSquared(p, a + ab * t);
    }

    /// <summary>Even-odd point-in-polygon test.</summary>
    public static bool PointInPolygon(ReadOnlySpan<Vector2> poly, Vector2 p)
    {
        bool inside = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
        {
            var a = poly[i]; var b = poly[j];
            if ((a.Y > p.Y) != (b.Y > p.Y) &&
                p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y + float.Epsilon) + a.X)
                inside = !inside;
        }
        return inside;
    }

    /// <summary>Parameters t in [0,1] where segment ab crosses the circle (c, r).</summary>
    public static int SegmentCircleIntersections(Vector2 a, Vector2 b, Vector2 c, float r, Span<float> ts)
    {
        var d = b - a; var f = a - c;
        float A = Vector2.Dot(d, d);
        if (A < 1e-12f) return 0;
        float B = 2 * Vector2.Dot(f, d);
        float C = Vector2.Dot(f, f) - r * r;
        float disc = B * B - 4 * A * C;
        if (disc < 0) return 0;
        disc = MathF.Sqrt(disc);
        int n = 0;
        float t1 = (-B - disc) / (2 * A), t2 = (-B + disc) / (2 * A);
        if (t1 >= 0 && t1 <= 1) ts[n++] = t1;
        if (t2 >= 0 && t2 <= 1 && MathF.Abs(t2 - t1) > 1e-6f) ts[n++] = t2;
        return n;
    }
}
