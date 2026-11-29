namespace NativeWrite.Core.Input;

/// <summary>Input behaviour, derived from the device profile and user preferences.</summary>
public sealed record InputSettings
{
    /// <summary>Single-finger touch draws (finger-drawing mode / smartboards whose pens report as touch).</summary>
    public bool TouchDraws { get; init; }
    /// <summary>Left mouse button draws instead of panning.</summary>
    public bool MouseDraws { get; init; }
    public bool PalmRejection { get; init; } = true;
    /// <summary>Touches starting within this window after the pen lifts are treated as palm.</summary>
    public int PenCooldownMs { get; init; } = 250;
    /// <summary>Contact diameter above which a touch is considered a palm (DIPs, ~13mm).</summary>
    public float PalmContactSizeDip { get; init; } = 50f;
    /// <summary>Movement before a touch becomes a pan rather than a tap.</summary>
    public float TouchSlopDip { get; init; } = 8f;
    /// <summary>In finger-drawing mode, a second finger within this window turns a stroke into a gesture.</summary>
    public int TwoFingerGraceMs { get; init; } = 150;
    public BarrelButtonAction BarrelButton { get; init; } = BarrelButtonAction.Eraser;
    public bool Inertia { get; init; } = true;

    public static InputSettings Tablet => new();
    public static InputSettings Smartboard => new() { TouchDraws = true, PalmContactSizeDip = 90f, TouchSlopDip = 14f };
    public static InputSettings Desktop => new() { MouseDraws = true };
}
