namespace NativeWrite.Core.Ink;

/// <summary>
/// Maps raw hardware pressure (0..1) to an effective pressure (0..1). A cubic Bezier through
/// (0,0) and (1,1) with two user-adjustable control points; presets cover the common cases.
/// </summary>
public sealed record PressureCurve(float C1X, float C1Y, float C2X, float C2Y)
{
    public static readonly PressureCurve Linear = new(0.33f, 0.33f, 0.66f, 0.66f);
    public static readonly PressureCurve Soft = new(0.15f, 0.45f, 0.45f, 0.95f);   // light touch reaches full width sooner
    public static readonly PressureCurve Firm = new(0.55f, 0.05f, 0.85f, 0.55f);   // requires more force

    public static PressureCurve FromPreset(string? name) => name?.ToLowerInvariant() switch
    {
        "soft" => Soft,
        "firm" => Firm,
        _ => Linear,
    };

    public float Map(float p)
    {
        if (float.IsNaN(p)) return InkPoint.NominalPressure;
        p = Math.Clamp(p, 0f, 1f);
        // Solve x(t) = p by Newton iteration, then evaluate y(t).
        float t = p;
        for (int i = 0; i < 6; i++)
        {
            float x = Bez(t, C1X, C2X) - p;
            float dx = BezD(t, C1X, C2X);
            if (MathF.Abs(dx) < 1e-5f) break;
            t = Math.Clamp(t - x / dx, 0f, 1f);
        }
        return Math.Clamp(Bez(t, C1Y, C2Y), 0f, 1f);
    }

    private static float Bez(float t, float c1, float c2)
    {
        float u = 1 - t;
        return 3 * u * u * t * c1 + 3 * u * t * t * c2 + t * t * t;
    }

    private static float BezD(float t, float c1, float c2)
    {
        float u = 1 - t;
        return 3 * u * u * c1 + 6 * u * t * (c2 - c1) + 3 * t * t * (1 - c2);
    }
}
