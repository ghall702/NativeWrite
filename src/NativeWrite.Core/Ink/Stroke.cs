using System.Numerics;
using NativeWrite.Core.Geometry;

namespace NativeWrite.Core.Ink;

/// <summary>
/// An immutable vector ink stroke in page-local millimetres. Immutability lets background
/// tasks (autosave, export, thumbnails) read page snapshots without locks while the UI
/// thread keeps writing.
/// </summary>
public sealed class Stroke
{
    private readonly InkPoint[] _points;
    private StrokeOutline? _outline;

    public Stroke(Guid id, StrokeStyle style, InkPoint[] points, bool hasPressure)
    {
        if (points.Length == 0) throw new ArgumentException("A stroke needs at least one point.", nameof(points));
        Id = id;
        Style = style;
        _points = points;
        HasPressure = hasPressure;
    }

    public Stroke(StrokeStyle style, InkPoint[] points, bool hasPressure) : this(Guid.NewGuid(), style, points, hasPressure) { }

    public Guid Id { get; }
    public StrokeStyle Style { get; }
    public bool HasPressure { get; }
    public ReadOnlySpan<InkPoint> Points => _points;
    public int PointCount => _points.Length;
    internal InkPoint[] PointArray => _points;

    /// <summary>Filled outline polygon, built lazily and cached for the current geometry settings.</summary>
    public StrokeOutline Outline
    {
        get
        {
            var o = _outline;
            if (o is null || o.SettingsVersion != StrokeGeometryBuilder.SettingsVersion)
            {
                o = StrokeGeometryBuilder.Build(this);
                _outline = o;
            }
            return o;
        }
    }

    /// <summary>Bounds including stroke width.</summary>
    public RectF Bounds => Outline.Bounds;

    /// <summary>Opaque per-renderer cache slot (e.g. a GPU geometry). Never serialised.</summary>
    public object? RenderCache { get; set; }

    public Stroke Transformed(Matrix3x2 m)
    {
        var pts = new InkPoint[_points.Length];
        for (int i = 0; i < pts.Length; i++)
            pts[i] = _points[i].WithPosition(Vector2.Transform(_points[i].Position, m));
        // Scale width by the geometric mean of the axis scale factors.
        float sx = new Vector2(m.M11, m.M12).Length(), sy = new Vector2(m.M21, m.M22).Length();
        float s = MathF.Sqrt(MathF.Max(1e-4f, sx * sy));
        var style = Style with { WidthMm = Math.Clamp(Style.WidthMm * s, 0.05f, 60f) };
        return new Stroke(Id, style, pts, HasPressure);
    }

    public Stroke WithPoints(InkPoint[] pts) => new(Guid.NewGuid(), Style, pts, HasPressure);
    public Stroke WithStyle(StrokeStyle style) => new(Id, style, _points, HasPressure);
    public Stroke CloneWithNewId(Vector2 offset) => Transformed(Matrix3x2.CreateTranslation(offset)) is var t
        ? new Stroke(Guid.NewGuid(), t.Style, t._points, HasPressure) : t;
}

/// <summary>Closed polygon outline of a stroke plus its bounds.</summary>
public sealed class StrokeOutline(Vector2[] polygon, RectF bounds, float opacity, int settingsVersion)
{
    public Vector2[] Polygon { get; } = polygon;
    public RectF Bounds { get; } = bounds;
    /// <summary>Effective opacity (style opacity, adjusted by pressure for pencil).</summary>
    public float Opacity { get; } = opacity;
    public int SettingsVersion { get; } = settingsVersion;
}
