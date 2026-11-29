using System.Numerics;
using NativeWrite.Core.Ink;

namespace NativeWrite.Tests;

internal static class TestUtil
{
    public static Stroke Line(float x0, float y0, float x1, float y1, int n = 20, ToolKind tool = ToolKind.Ballpoint, float width = 0.5f, bool pressure = true)
    {
        var pts = new InkPoint[n];
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)(n - 1);
            pts[i] = new InkPoint(x0 + (x1 - x0) * t, y0 + (y1 - y0) * t, pressure ? 0.3f + 0.4f * t : InkPoint.NominalPressure, 0, 0, (uint)(i * 4));
        }
        return new Stroke(new StrokeStyle(tool, ArgbColor.Black, width, ToolBehavior.DefaultOpacity(tool)), pts, pressure);
    }

    public static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "nwtests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }
}
