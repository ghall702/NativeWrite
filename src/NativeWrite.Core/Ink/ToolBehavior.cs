namespace NativeWrite.Core.Ink;

/// <summary>
/// Per-tool rendering characteristics. These describe how raw input is turned into
/// geometry; they are not stored per stroke, so improving a tool improves existing notes.
/// </summary>
public sealed record ToolBehavior(
    float MinWidthFactor,      // width at zero pressure relative to nominal width
    float MaxWidthFactor,      // width at full pressure
    bool PressureAffectsOpacity,
    float MinOpacityFactor,
    float StartTaperMm,        // taper length at stroke start (0 = none)
    float EndTaperMm,
    float NibAngleInfluence,   // 0..1, fountain-pen calligraphic width variation by direction
    float Smoothing,           // 0..1 stabilisation strength
    bool FlatCaps)
{
    public static ToolBehavior For(ToolKind kind) => kind switch
    {
        ToolKind.Ballpoint => new(0.65f, 1.15f, false, 1f, 0f, 0f, 0f, 0.25f, false),
        ToolKind.Fountain => new(0.25f, 1.6f, false, 1f, 0.8f, 1.2f, 0.35f, 0.3f, false),
        ToolKind.Pencil => new(0.55f, 1.1f, true, 0.35f, 0f, 0.4f, 0f, 0.2f, false),
        ToolKind.Marker => new(1f, 1f, false, 1f, 0f, 0f, 0f, 0.35f, false),
        ToolKind.Highlighter => new(1f, 1f, false, 1f, 0f, 0f, 0f, 0.45f, true),
        _ => new(1f, 1f, false, 1f, 0f, 0f, 0f, 0f, false),
    };

    /// <summary>Default opacity a tool is created with (highlighter is translucent).</summary>
    public static float DefaultOpacity(ToolKind kind) => kind switch
    {
        ToolKind.Highlighter => 0.38f,
        ToolKind.Pencil => 0.85f,
        _ => 1f,
    };
}
