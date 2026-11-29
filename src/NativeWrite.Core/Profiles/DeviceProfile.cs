using NativeWrite.Core.Input;

namespace NativeWrite.Core.Profiles;

public enum DeviceProfileKind { Tablet = 0, Smartboard = 1, Desktop = 2 }

public enum Handedness { Right = 0, Left = 1 }

public enum ToolbarPlacement { Top = 0, Bottom = 1 }

/// <summary>
/// Interaction and layout defaults for a class of device. These are genuinely different
/// layouts (placement, density, input routing), not a uniform scale factor.
/// </summary>
public sealed record DeviceProfile
{
    public required DeviceProfileKind Kind { get; init; }
    public required string DisplayName { get; init; }
    /// <summary>Size of toolbar touch targets in DIPs.</summary>
    public double ToolbarButtonSize { get; init; } = 40;
    public double ToolbarIconSize { get; init; } = 18;
    public double ToolbarHeight { get; init; } = 52;
    public double HeaderHeight { get; init; } = 44;
    public double PanelTextSize { get; init; } = 14;
    public double PanelWidth { get; init; } = 340;
    public int QuickColorCount { get; init; } = 3;
    public ToolbarPlacement Toolbar { get; init; } = ToolbarPlacement.Top;
    public bool ShowLargeUndoRedo { get; init; }
    public bool ShowQuickPageButton { get; init; }
    public bool ShowCaptureButton { get; init; } = true;
    public required InputSettings Input { get; init; }

    public static DeviceProfile Tablet { get; } = new()
    {
        Kind = DeviceProfileKind.Tablet,
        DisplayName = "Tablet or Microsoft Surface",
        ToolbarButtonSize = 44, ToolbarIconSize = 19, ToolbarHeight = 54, HeaderHeight = 46,
        Input = InputSettings.Tablet,
    };

    public static DeviceProfile Smartboard { get; } = new()
    {
        Kind = DeviceProfileKind.Smartboard,
        DisplayName = "Interactive smartboard",
        ToolbarButtonSize = 72, ToolbarIconSize = 30, ToolbarHeight = 92, HeaderHeight = 60,
        PanelTextSize = 20, PanelWidth = 520, QuickColorCount = 6,
        Toolbar = ToolbarPlacement.Bottom, ShowLargeUndoRedo = true, ShowQuickPageButton = true,
        Input = InputSettings.Smartboard,
    };

    public static DeviceProfile Desktop { get; } = new()
    {
        Kind = DeviceProfileKind.Desktop,
        DisplayName = "Desktop or laptop",
        ToolbarButtonSize = 34, ToolbarIconSize = 16, ToolbarHeight = 44, HeaderHeight = 40,
        PanelTextSize = 13, PanelWidth = 320,
        Input = InputSettings.Desktop,
    };

    public static DeviceProfile For(DeviceProfileKind k) => k switch
    {
        DeviceProfileKind.Smartboard => Smartboard,
        DeviceProfileKind.Desktop => Desktop,
        _ => Tablet,
    };
}

/// <summary>Hardware facts gathered by the platform layer (GetPointerDevices, monitor info).</summary>
public sealed record HardwareInfo
{
    public bool HasIntegratedPen { get; init; }
    public bool HasExternalPen { get; init; }
    public bool HasTouch { get; init; }
    public int MaxTouchContacts { get; init; }
    /// <summary>Diagonal of the touch-capable display in inches (0 if unknown).</summary>
    public double TouchDisplayDiagonalInches { get; init; }
    public bool IsArm64 { get; init; }
    public string? Manufacturer { get; init; }
    public string? Model { get; init; }
}

public static class ProfileRecommender
{
    /// <summary>Large touch display → smartboard; pen or touch → tablet; otherwise desktop.</summary>
    public static (DeviceProfileKind Kind, string Reason) Recommend(HardwareInfo hw)
    {
        if (hw.HasTouch && hw.TouchDisplayDiagonalInches >= 40)
            return (DeviceProfileKind.Smartboard, $"Detected a {hw.TouchDisplayDiagonalInches:0}\" touch display");
        if (hw.HasIntegratedPen || hw.HasExternalPen)
        {
            bool surface = hw.Manufacturer?.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) == true
                           && hw.Model?.Contains("Surface", StringComparison.OrdinalIgnoreCase) == true;
            return (DeviceProfileKind.Tablet, surface ? $"Detected {hw.Model} with pen support" : "Detected pen support");
        }
        if (hw.HasTouch) return (DeviceProfileKind.Tablet, "Detected a touchscreen");
        return (DeviceProfileKind.Desktop, "No pen or touchscreen detected");
    }
}
