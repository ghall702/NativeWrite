namespace NativeWrite.Core.Ink;

public enum ToolKind : byte
{
    Ballpoint = 0,
    Fountain = 1,
    Pencil = 2,
    Marker = 3,
    Highlighter = 4,
    StrokeEraser = 20,
    AreaEraser = 21,
    Lasso = 30,
    /// <summary>Select text in a PDF (handled by the PDF view).</summary>
    TextSelect = 31,
}

public static class ToolKindExtensions
{
    public static bool IsInkTool(this ToolKind k) => k <= ToolKind.Highlighter;
    public static bool IsEraser(this ToolKind k) => k is ToolKind.StrokeEraser or ToolKind.AreaEraser;
}

/// <summary>ARGB colour packed into a uint (0xAARRGGBB).</summary>
public readonly record struct ArgbColor(uint Value)
{
    public byte A => (byte)(Value >> 24);
    public byte R => (byte)(Value >> 16);
    public byte G => (byte)(Value >> 8);
    public byte B => (byte)Value;
    public static ArgbColor FromArgb(byte a, byte r, byte g, byte b) => new((uint)(a << 24 | r << 16 | g << 8 | b));
    public static ArgbColor FromRgb(uint rgb) => new(0xFF000000u | (rgb & 0xFFFFFF));
    public ArgbColor WithAlpha(byte a) => new((Value & 0x00FFFFFFu) | ((uint)a << 24));
    /// <summary>Relative luminance 0..1 (sRGB approximation) used to adapt template line colours.</summary>
    public float Luminance => (0.2126f * R + 0.7152f * G + 0.0722f * B) / 255f;
    public override string ToString() => $"#{Value:X8}";
    public static ArgbColor Parse(string s)
    {
        s = s.TrimStart('#');
        uint v = Convert.ToUInt32(s, 16);
        return s.Length <= 6 ? FromRgb(v) : new ArgbColor(v);
    }
    public static readonly ArgbColor Black = new(0xFF000000);
    public static readonly ArgbColor White = new(0xFFFFFFFF);
}

/// <summary>Visual style of an ink stroke. Width is the nominal width in millimetres.</summary>
public readonly record struct StrokeStyle(ToolKind Tool, ArgbColor Color, float WidthMm, float Opacity)
{
    public static StrokeStyle Default => new(ToolKind.Ballpoint, ArgbColor.FromRgb(0x1A1A1A), 0.5f, 1f);
}
