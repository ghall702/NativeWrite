using System.Numerics;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;

namespace NativeWrite.Tests;

public class InkTests
{
    [Fact]
    public void Outline_EnclosesCentreLine_AndIsClosedPolygon()
    {
        var s = TestUtil.Line(10, 10, 60, 30);
        var o = s.Outline;
        Assert.True(o.Polygon.Length >= 12); // caps + simplified straight sides
        // Every sample lies inside the filled outline.
        foreach (var p in s.Points)
            Assert.True(GeometryMath.PointInPolygon(o.Polygon, p.Position) || MinDist(o.Polygon, p.Position) < 0.05f);
        Assert.True(o.Bounds.Contains(new Vector2(10, 10)));
        Assert.True(o.Bounds.Contains(new Vector2(60, 30)));
    }

    [Fact]
    public void Pressure_IncreasesWidth_ButNoPressureIsNominal()
    {
        var light = Make(0.1f, true); var heavy = Make(0.95f, true); var none = Make(float.NaN, false);
        Assert.True(heavy.Bounds.Height > light.Bounds.Height * 1.3f);
        // Without hardware pressure the width is exactly nominal: never simulated.
        Assert.InRange(none.Bounds.Height, 0.95f, 1.05f);

        static Stroke Make(float p, bool hasP)
        {
            var pts = Enumerable.Range(0, 30).Select(i => new InkPoint(i, 50, p, 0, 0, 0)).ToArray();
            return new Stroke(new StrokeStyle(ToolKind.Fountain, ArgbColor.Black, 1f, 1f), pts, hasP);
        }
    }

    [Fact]
    public void SinglePoint_ProducesDot()
    {
        var s = new Stroke(StrokeStyle.Default, new[] { new InkPoint(5, 5, 0.5f, 0, 0, 0) }, true);
        Assert.True(s.Outline.Polygon.Length >= 12);
        Assert.InRange(s.Bounds.Width, 0.2f, 1f);
    }

    [Fact]
    public void SharpCorner_StaysCoveredWithRoundJoin()
    {
        var pts = new[] { new InkPoint(0, 0, .5f, 0, 0, 0), new InkPoint(10, 0, .5f, 0, 0, 0), new InkPoint(0, 1, .5f, 0, 0, 0) };
        var s = new Stroke(new StrokeStyle(ToolKind.Marker, ArgbColor.Black, 2f, 1f), pts, false);
        Assert.True(s.Bounds.Right >= 10.9f, "outer side of the hairpin must be rounded out to the full radius");
    }

    [Fact]
    public void PressureCurve_PresetsAreMonotonicAndBounded()
    {
        foreach (var c in new[] { PressureCurve.Linear, PressureCurve.Soft, PressureCurve.Firm })
        {
            float prev = -1;
            for (float p = 0; p <= 1.0001f; p += 0.05f)
            {
                float v = c.Map(p);
                Assert.InRange(v, 0f, 1f);
                Assert.True(v >= prev - 1e-4f);
                prev = v;
            }
        }
        Assert.True(PressureCurve.Soft.Map(0.3f) > PressureCurve.Linear.Map(0.3f));
        Assert.True(PressureCurve.Firm.Map(0.3f) < PressureCurve.Linear.Map(0.3f));
    }

    [Fact]
    public void StrokeEraser_HitsOnlyNearbyStrokes()
    {
        var s = TestUtil.Line(0, 0, 50, 0);
        Assert.True(InkHitTesting.HitsStroke(s, new Vector2(25, 1), 1f));
        Assert.False(InkHitTesting.HitsStroke(s, new Vector2(25, 5), 1f));
        Assert.True(InkHitTesting.HitsStroke(s, new Vector2(25, 10), new Vector2(25, -10), 0.5f)); // swept path crosses
    }

    [Fact]
    public void AreaEraser_SplitsStrokeInTwo_WithExactEdges()
    {
        var s = TestUtil.Line(0, 0, 100, 0, n: 50);
        var parts = InkHitTesting.EraseArea(s, new Vector2(50, 0), 5f);
        Assert.NotNull(parts);
        Assert.Equal(2, parts!.Count);
        float reach = 5f + 0.25f;
        Assert.InRange(parts[0].Points[^1].X, 50 - reach - 0.01f, 50 - reach + 0.01f);
        Assert.InRange(parts[1].Points[0].X, 50 + reach - 0.01f, 50 + reach + 0.01f);
        Assert.Null(InkHitTesting.EraseArea(s, new Vector2(50, 30), 5f));
        var all = InkHitTesting.EraseArea(s, new Vector2(50, 0), 80f);
        Assert.Empty(all!);
    }

    [Fact]
    public void Lasso_SelectsEnclosedStrokes()
    {
        var inside = TestUtil.Line(10, 10, 20, 20);
        var outside = TestUtil.Line(60, 60, 80, 80);
        var lasso = new[] { new Vector2(0, 0), new Vector2(40, 0), new Vector2(40, 40), new Vector2(0, 40) };
        var b = RectF.FromPoints(lasso);
        Assert.True(InkHitTesting.IsInLasso(inside, lasso, b));
        Assert.False(InkHitTesting.IsInLasso(outside, lasso, b));
    }

    [Fact]
    public void Transform_MovesAndScalesWidth()
    {
        var s = TestUtil.Line(0, 0, 10, 0, width: 1f);
        var t = s.Transformed(Matrix3x2.CreateScale(2f) * Matrix3x2.CreateTranslation(5, 5));
        Assert.Equal(s.Id, t.Id);
        Assert.Equal(2f, t.Style.WidthMm, 3);
        Assert.Equal(25f, t.Points[^1].X, 3);
    }

    private static float MinDist(Vector2[] poly, Vector2 p) => poly.Min(q => Vector2.Distance(q, p));
}
