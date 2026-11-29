using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Templates;

namespace NativeWrite.App.Rendering;

/// <summary>Draws templates with Win2D in page millimetres; keeps hairlines at least ~0.75 px wide.</summary>
internal sealed class Win2DTemplateCanvas(CanvasDrawingSession ds, float pixelsPerMm) : ITemplateCanvas
{
    private static readonly CanvasStrokeStyle Round = new() { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round };
    private static readonly CanvasStrokeStyle Dashed = new() { DashStyle = CanvasDashStyle.Dash, StartCap = CanvasCapStyle.Flat, EndCap = CanvasCapStyle.Flat };
    private static readonly Dictionary<(float, bool), CanvasTextFormat> Formats = new();

    private float W(float mm) => MathF.Max(mm, 0.75f / MathF.Max(0.01f, pixelsPerMm));

    public void FillRect(RectF r, ArgbColor c) => ds.FillRectangle(r.X, r.Y, r.Width, r.Height, c.ToColor());
    public void StrokeRect(RectF r, float w, ArgbColor c) => ds.DrawRectangle(r.X, r.Y, r.Width, r.Height, c.ToColor(), W(w));
    public void Line(Vector2 a, Vector2 b, float w, ArgbColor c, bool dashed = false) => ds.DrawLine(a, b, c.ToColor(), W(w), dashed ? Dashed : Round);
    public void Dot(Vector2 p, float r, ArgbColor c) => ds.FillCircle(p, MathF.Max(r, 0.6f / MathF.Max(0.01f, pixelsPerMm)), c.ToColor());

    public void Text(string text, Vector2 origin, float sizeMm, ArgbColor c, bool bold = false)
    {
        if (!Formats.TryGetValue((sizeMm, bold), out var f))
        {
            f = new CanvasTextFormat
            {
                FontFamily = "Segoe UI", FontSize = sizeMm, WordWrapping = CanvasWordWrapping.NoWrap,
                FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            };
            Formats[(sizeMm, bold)] = f;
        }
        // Template origins are baselines (as in PDF); Win2D draws from the top of the line box.
        ds.DrawText(text, origin.X, origin.Y - sizeMm * 0.95f, c.ToColor(), f);
    }
}
