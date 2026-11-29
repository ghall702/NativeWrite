using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NativeWrite.Core.Ink;
using Windows.UI;

namespace NativeWrite.App;

/// <summary>Visual language: white surfaces, very light grey workspace, restrained accent.</summary>
public static class Theme
{
    public static readonly Color Accent = Color.FromArgb(255, 47, 98, 240);
    public static readonly Color AccentSoft = Color.FromArgb(255, 233, 239, 255);
    public static readonly Color Surface = Colors.White;
    public static readonly Color Workspace = Color.FromArgb(255, 242, 243, 245);
    public static readonly Color Divider = Color.FromArgb(255, 230, 231, 234);
    public static readonly Color TextPrimary = Color.FromArgb(255, 26, 26, 28);
    public static readonly Color TextSecondary = Color.FromArgb(255, 107, 114, 128);
    public static readonly Color Selected = Color.FromArgb(255, 236, 238, 242);
    public static readonly Color Danger = Color.FromArgb(255, 214, 48, 49);
    public static readonly Color PageShadow = Color.FromArgb(28, 0, 0, 0);

    public const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";
    public static readonly FontFamily Icons = new(IconFont);

    public static SolidColorBrush Brush(Color c) => new(c);
    public static Color ToColor(this ArgbColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);
    public static ArgbColor ToArgb(this Color c) => ArgbColor.FromArgb(c.A, c.R, c.G, c.B);

    /// <summary>Honours the Windows "Animation effects" setting unless overridden.</summary>
    public static bool ReduceMotion { get; set; }

    public static void Install(ResourceDictionary resources)
    {
        try { ReduceMotion = !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled; } catch { }
        resources["OverlayCornerRadius"] = new CornerRadius(16);
        resources["ControlCornerRadius"] = new CornerRadius(8);
        resources["AccentFillColorDefaultBrush"] = Brush(Accent);
        resources["SystemAccentColor"] = Accent;
    }

    public static TextBlock Text(string text, double size = 14, bool bold = false, Color? color = null) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = Brush(color ?? TextPrimary),
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static FontIcon Glyph(string glyph, double size = 18, Color? color = null) => new()
    {
        Glyph = glyph,
        FontFamily = Icons,
        FontSize = size,
        Foreground = Brush(color ?? TextPrimary),
    };
}

/// <summary>Icon glyph code points (Segoe Fluent Icons / MDL2 Assets).</summary>
public static class Glyphs
{
    public const string Back = "";
    public const string Pen = "";
    public const string Highlighter = "";
    public const string Eraser = "";
    public const string Undo = "";
    public const string Redo = "";
    public const string More = "";
    public const string FullScreen = "";
    public const string ExitFullScreen = "";
    public const string Pages = "";
    public const string Page = "";
    public const string Style = "";
    public const string Camera = "";
    public const string Picture = "";
    public const string Add = "";
    public const string Close = "";
    public const string Delete = "";
    public const string Copy = "";
    public const string Cut = "";
    public const string Paste = "";
    public const string Share = "";
    public const string Settings = "";
    public const string Search = "";
    public const string Folder = "";
    public const string NewFolder = "";
    public const string Rename = "";
    public const string Lock = "";
    public const string Unlock = "";
    public const string Crop = "";
    public const string Star = "";
    public const string StarFill = "";
    public const string Recent = "";
    public const string Notes = "";
    public const string Save = "";
    public const string Board = "";
    public const string Laptop = "";
    public const string Tablet = "";
    public const string Check = "";
    public const string Minimize = "";
    public const string Duplicate = "";
    public const string MoveUp = "";
    public const string MoveDown = "";
    public const string Left = "";
    public const string Right = "";
    public const string Zoom = "";
    public const string Pdf = "";
    public const string Image = "";
}
