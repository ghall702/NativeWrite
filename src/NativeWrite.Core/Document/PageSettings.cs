using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;

namespace NativeWrite.Core.Document;

public enum PageOrientation : byte { Portrait = 0, Landscape = 1 }

/// <summary>Document geometry: discrete pages or one infinitely growing page.</summary>
public enum PageMode : byte { IndividualPages = 0, Infinite = 1 }

/// <summary>Navigation behaviour; independent of geometry and appearance.</summary>
public enum ScrollDirection : byte { Vertical = 0, Horizontal = 1, TwoPageHorizontal = 2 }

/// <summary>
/// Document-level page settings. Appearance (background), geometry (orientation, mode) and
/// navigation (scroll direction) are deliberately separate properties.
/// </summary>
public sealed record PageSettings
{
    public PageOrientation Orientation { get; init; } = PageOrientation.Portrait;
    public PageMode Mode { get; init; } = PageMode.IndividualPages;
    public ScrollDirection Scroll { get; init; } = ScrollDirection.Vertical;
    public ArgbColor Background { get; init; } = ArgbColor.White;
    /// <summary>
    /// False for annotation layers over PDFs and slides: the page set mirrors the source document,
    /// so writing never adds or grows pages.
    /// </summary>
    public bool AutoAddPages { get; init; } = true;

    /// <summary>Template given to newly created pages.</summary>
    public string DefaultTemplateId { get; init; } = Templates.TemplateIds.Blank;

    [System.Text.Json.Serialization.JsonIgnore]
    public SizeMm PageSize => Orientation == PageOrientation.Portrait ? SizeMm.A4Portrait : SizeMm.A4Landscape;

    public static PageSettings Default { get; } = new();
}

public static class PaperColors
{
    public static readonly (string Name, ArgbColor Color)[] Swatches =
    {
        ("White", ArgbColor.FromRgb(0xFFFFFF)),
        ("Off-white", ArgbColor.FromRgb(0xFAF8F3)),
        ("Cream", ArgbColor.FromRgb(0xF6EBD0)),
        ("Light grey", ArgbColor.FromRgb(0xE6E7EA)),
        ("Pale blue", ArgbColor.FromRgb(0xDDEBF5)),
        ("Pale pink", ArgbColor.FromRgb(0xF4E0E3)),
        ("Pale green", ArgbColor.FromRgb(0xE1F0DF)),
        ("Black", ArgbColor.FromRgb(0x1C1C1E)),
    };
}
