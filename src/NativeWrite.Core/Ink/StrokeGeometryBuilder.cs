using System.Numerics;
using NativeWrite.Core.Geometry;

namespace NativeWrite.Core.Ink;

/// <summary>
/// Converts raw ink samples into a filled outline polygon:
///  1. remove duplicate samples,
///  2. light centred stabilisation (no causal lag at the pen tip),
///  3. Catmull-Rom interpolation for smooth curves between sparse samples,
///  4. per-point width from pressure curve, tool behaviour, tapers and nib angle,
///  5. offset curves with round joins and round (or chisel) caps.
/// The outline must be filled with the non-zero winding rule so self-overlaps of a single
/// stroke never double-blend (this is what keeps highlighters free of dark patches).
/// </summary>
public static class StrokeGeometryBuilder
{
    private static PressureCurve _curve = PressureCurve.Linear;
    private static int _settingsVersion = 1;

    public static int SettingsVersion => _settingsVersion;

    /// <summary>Global pressure curve. Changing it invalidates cached outlines.</summary>
    public static PressureCurve PressureCurve
    {
        get => _curve;
        set { if (!Equals(_curve, value)) { _curve = value; Interlocked.Increment(ref _settingsVersion); } }
    }

    private const float MinSampleDistance = 0.02f;   // mm
    private const float MaxSegmentLength = 0.3f;     // mm, interpolation density
    private const float MinWidth = 0.04f;            // mm

    public static StrokeOutline Build(Stroke stroke) =>
        Build(stroke.Points, stroke.Style, stroke.HasPressure);

    /// <param name="simplify">Remove near-collinear vertices (committed strokes). Live strokes skip it.</param>
    public static StrokeOutline Build(ReadOnlySpan<InkPoint> raw, StrokeStyle style, bool hasPressure, bool simplify = true)
    {
        int version = _settingsVersion;
        var behavior = ToolBehavior.For(style.Tool);
        var curve = _curve;

        // 1. Deduplicate.
        var pts = new List<Vector2>(raw.Length);
        var prs = new List<float>(raw.Length);
        foreach (var p in raw)
        {
            var v = p.Position;
            float pr = hasPressure ? curve.Map(p.Pressure) : float.NaN;
            if (pts.Count > 0 && Vector2.DistanceSquared(pts[^1], v) < MinSampleDistance * MinSampleDistance)
            {
                if (hasPressure) prs[^1] = MathF.Max(prs[^1], pr);
                continue;
            }
            pts.Add(v);
            prs.Add(pr);
        }

        float opacity = style.Opacity;
        if (behavior.PressureAffectsOpacity && hasPressure && prs.Count > 0)
        {
            float avg = 0; foreach (var p in prs) avg += p; avg /= prs.Count;
            opacity *= behavior.MinOpacityFactor + (1 - behavior.MinOpacityFactor) * avg;
        }

        float nominal = MathF.Max(MinWidth, style.WidthMm);

        if (pts.Count == 1)
        {
            float w = WidthAt(nominal, behavior, hasPressure, prs[0]);
            var dot = Circle(pts[0], w / 2);
            return new StrokeOutline(dot, RectF.FromPoints(dot), opacity, version);
        }

        // 2. Stabilise (centred moving average, endpoints pinned).
        if (behavior.Smoothing > 0 && pts.Count > 3) Stabilise(pts, behavior.Smoothing);

        // Smooth pressure lightly to remove digitiser jitter.
        if (hasPressure && prs.Count > 2)
        {
            float prev = prs[0];
            for (int i = 1; i < prs.Count; i++) { prev = prev + (prs[i] - prev) * 0.55f; prs[i] = prev; }
        }

        // 3. Catmull-Rom interpolation.
        var dense = new List<Vector2>(pts.Count * 3);
        var densePr = new List<float>(pts.Count * 3);
        for (int i = 0; i < pts.Count - 1; i++)
        {
            Vector2 p0 = pts[Math.Max(0, i - 1)], p1 = pts[i], p2 = pts[i + 1], p3 = pts[Math.Min(pts.Count - 1, i + 2)];
            float len = Vector2.Distance(p1, p2);
            int steps = Math.Clamp((int)MathF.Ceiling(len / MaxSegmentLength), 1, 24);
            for (int s = 0; s < steps; s++)
            {
                float t = s / (float)steps;
                dense.Add(CatmullRom(p0, p1, p2, p3, t));
                densePr.Add(hasPressure ? prs[i] + (prs[i + 1] - prs[i]) * t : float.NaN);
            }
        }
        dense.Add(pts[^1]);
        densePr.Add(prs[^1]);

        // 4. Widths (with arc-length based tapers).
        int n = dense.Count;
        var radius = new float[n];
        var arc = new float[n];
        for (int i = 1; i < n; i++) arc[i] = arc[i - 1] + Vector2.Distance(dense[i - 1], dense[i]);
        float total = arc[^1];
        for (int i = 0; i < n; i++)
        {
            float w = WidthAt(nominal, behavior, hasPressure, densePr[i]);
            if (hasPressure)
            {
                if (behavior.StartTaperMm > 0) w *= TaperFactor(arc[i], behavior.StartTaperMm);
                if (behavior.EndTaperMm > 0) w *= TaperFactor(total - arc[i], behavior.EndTaperMm);
            }
            if (behavior.NibAngleInfluence > 0)
            {
                var d = dense[Math.Min(n - 1, i + 1)] - dense[Math.Max(0, i - 1)];
                if (d.LengthSquared() > 1e-10f)
                {
                    // Nib held at 45 degrees: strokes across the nib are thicker than along it.
                    float ang = MathF.Atan2(d.Y, d.X) - MathF.PI / 4;
                    float k = MathF.Abs(MathF.Sin(ang));
                    w *= 1 - behavior.NibAngleInfluence + behavior.NibAngleInfluence * (0.35f + 0.65f * k) * 1.3f;
                }
            }
            radius[i] = MathF.Max(MinWidth, w) / 2;
        }

        // 5. Offset outline.
        var left = new List<Vector2>(n + 16);
        var right = new List<Vector2>(n + 16);
        for (int i = 0; i < n; i++)
        {
            Vector2 p = dense[i];
            Vector2 dIn = i > 0 ? Normalize(p - dense[i - 1]) : Vector2.Zero;
            Vector2 dOut = i < n - 1 ? Normalize(dense[i + 1] - p) : Vector2.Zero;
            if (dIn == Vector2.Zero) dIn = dOut;
            if (dOut == Vector2.Zero) dOut = dIn;
            if (dIn == Vector2.Zero) continue;
            Vector2 nIn = Perp(dIn), nOut = Perp(dOut);
            float r = radius[i];
            float cos = Vector2.Dot(nIn, nOut);
            if (cos > 0.92f)
            {
                var nAvg = Normalize(nIn + nOut);
                if (nAvg == Vector2.Zero) nAvg = nIn;
                float miter = MathF.Min(1.6f, 1f / MathF.Max(0.6f, Vector2.Dot(nAvg, nIn)));
                left.Add(p + nAvg * r * miter);
                right.Add(p - nAvg * r * miter);
            }
            else
            {
                // Sharp turn: emit an arc on both sides. The inner side forms a small loop
                // fully inside the stroke body, which non-zero filling covers.
                AppendArc(left, p, nIn, nOut, r);
                AppendArc(right, p, -nIn, -nOut, r);
            }
        }

        if (left.Count < 2)
        {
            var dot = Circle(dense[0], radius[0]);
            return new StrokeOutline(dot, RectF.FromPoints(dot), opacity, version);
        }

        if (simplify)
        {
            left = Simplify(left, SimplifyTolerance);
            right = Simplify(right, SimplifyTolerance);
        }
        var poly = new List<Vector2>(left.Count + right.Count + 64);
        poly.AddRange(left);
        // End cap.
        Vector2 endDir = Normalize(dense[^1] - dense[^2]);
        if (endDir == Vector2.Zero) endDir = new Vector2(1, 0);
        AppendCap(poly, dense[^1], Perp(endDir), radius[^1], behavior.FlatCaps);
        for (int i = right.Count - 1; i >= 0; i--) poly.Add(right[i]);
        // Start cap.
        Vector2 startDir = Normalize(dense[1] - dense[0]);
        if (startDir == Vector2.Zero) startDir = new Vector2(1, 0);
        AppendCap(poly, dense[0], -Perp(startDir), radius[0], behavior.FlatCaps);

        var arr = poly.ToArray();
        return new StrokeOutline(arr, RectF.FromPoints(arr), opacity, version);
    }

    /// <summary>Maximum deviation removed by simplification: 6 µm (0.2 px at 8× zoom), invisible even at maximum zoom.</summary>
    public const float SimplifyTolerance = 0.006f;

    /// <summary>
    /// Linear-time simplification: a vertex is dropped when it lies within the tolerance of the
    /// segment joining the last kept vertex and the next vertex. Interpolation produces many nearly
    /// collinear vertices; dropping them shrinks GPU paths, PDF output and memory.
    /// </summary>
    internal static List<Vector2> Simplify(List<Vector2> pts, float tolerance)
    {
        int n = pts.Count;
        if (n < 8) return pts;
        float tol2 = tolerance * tolerance;
        var result = new List<Vector2>(n / 2) { pts[0] };
        var last = pts[0];
        for (int i = 1; i < n - 1; i++)
        {
            if (GeometryMath.DistanceSqToSegment(pts[i], last, pts[i + 1]) <= tol2) continue;
            result.Add(pts[i]);
            last = pts[i];
        }
        result.Add(pts[n - 1]);
        return result;
    }

    private static float WidthAt(float nominal, ToolBehavior b, bool hasPressure, float pressure)
    {
        if (!hasPressure || float.IsNaN(pressure)) return nominal; // never simulate pressure
        return nominal * (b.MinWidthFactor + (b.MaxWidthFactor - b.MinWidthFactor) * pressure);
    }

    private static float TaperFactor(float distance, float taperLen)
    {
        float t = Math.Clamp(distance / taperLen, 0f, 1f);
        return 0.3f + 0.7f * (t * t * (3 - 2 * t));
    }

    private static void Stabilise(List<Vector2> pts, float strength)
    {
        int radius = strength >= 0.4f ? 2 : 1;
        var src = pts.ToArray();
        for (int i = 1; i < src.Length - 1; i++)
        {
            Vector2 sum = src[i] * 2; float wsum = 2;
            for (int k = 1; k <= radius; k++)
            {
                float w = 1f / k;
                int a = i - k, b = i + k;
                if (a < 0 || b >= src.Length) break; // keep symmetric window -> no drift near ends
                sum += (src[a] + src[b]) * w; wsum += 2 * w;
            }
            var avg = sum / wsum;
            pts[i] = Vector2.Lerp(src[i], avg, Math.Clamp(strength * 1.6f, 0f, 1f));
        }
    }

    private static Vector2 CatmullRom(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        return 0.5f * (2 * p1 + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (-p0 + 3 * p1 - 3 * p2 + p3) * t3);
    }

    private static Vector2 Normalize(Vector2 v)
    {
        float l = v.Length();
        return l < 1e-7f ? Vector2.Zero : v / l;
    }

    /// <summary>Left-hand normal.</summary>
    private static Vector2 Perp(Vector2 d) => new(-d.Y, d.X);

    private static int ArcSegments(float r) => Math.Clamp((int)(r * 6) + 6, 6, 32);

    private static void AppendArc(List<Vector2> list, Vector2 c, Vector2 from, Vector2 to, float r)
    {
        float a0 = MathF.Atan2(from.Y, from.X), a1 = MathF.Atan2(to.Y, to.X);
        float sweep = a1 - a0;
        while (sweep > MathF.PI) sweep -= 2 * MathF.PI;
        while (sweep < -MathF.PI) sweep += 2 * MathF.PI;
        int segs = Math.Max(2, (int)(ArcSegments(r) * MathF.Abs(sweep) / MathF.PI));
        for (int s = 0; s <= segs; s++)
        {
            float a = a0 + sweep * s / segs;
            list.Add(c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r);
        }
    }

    /// <summary>Cap from the side at +normal round to -normal through the forward direction.</summary>
    private static void AppendCap(List<Vector2> list, Vector2 c, Vector2 normal, float r, bool flat)
    {
        if (flat)
        {
            var fwd = new Vector2(normal.Y, -normal.X);
            list.Add(c + normal * r + fwd * r * 0.15f);
            list.Add(c - normal * r + fwd * r * 0.15f);
            return;
        }
        float a0 = MathF.Atan2(normal.Y, normal.X);
        int segs = ArcSegments(r);
        for (int s = 1; s < segs; s++)
        {
            float a = a0 - MathF.PI * s / segs;
            list.Add(c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r);
        }
    }

    private static Vector2[] Circle(Vector2 c, float r)
    {
        int segs = ArcSegments(r) * 2;
        var arr = new Vector2[segs];
        for (int i = 0; i < segs; i++)
        {
            float a = 2 * MathF.PI * i / segs;
            arr[i] = c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r;
        }
        return arr;
    }
}
