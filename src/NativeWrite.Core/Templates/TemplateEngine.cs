using System.Numerics;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;

namespace NativeWrite.Core.Templates;

/// <summary>
/// Minimal drawing surface for paper templates, in page millimetres. Implemented by the
/// GPU renderer (Win2D), the PDF exporter and thumbnail generators, so a template is
/// defined once and rendered identically everywhere.
/// </summary>
public interface ITemplateCanvas
{
    void FillRect(RectF r, ArgbColor color);
    void StrokeRect(RectF r, float widthMm, ArgbColor color);
    void Line(Vector2 a, Vector2 b, float widthMm, ArgbColor color, bool dashed = false);
    void Dot(Vector2 center, float radiusMm, ArgbColor color);
    void Text(string text, Vector2 origin, float sizeMm, ArgbColor color, bool bold = false);
}

public enum TemplateCategory { Basic, Academic, Planners, Journals, Covers }

/// <summary>Template colours derived from the paper background so lines stay legible on dark paper.</summary>
public readonly record struct TemplatePalette(ArgbColor Paper, ArgbColor Line, ArgbColor StrongLine, ArgbColor Accent, ArgbColor Text)
{
    public static TemplatePalette For(ArgbColor paper)
    {
        bool dark = paper.Luminance < 0.45f;
        return dark
            ? new(paper, new(0x40FFFFFF), new(0x70FFFFFF), new(0xA0FF7A7A), new(0xB0FFFFFF))
            : new(paper, new(0xFFC9D3DE), new(0xFF9FAFC0), new(0xFFE59A9A), new(0xFF7A8794));
    }
}

public enum TemplateKind { Procedural, Image }

public sealed class TemplateDefinition
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required TemplateCategory Category { get; init; }
    public TemplateKind Kind { get; init; } = TemplateKind.Procedural;
    /// <summary>Procedural draw routine; receives the page size so it adapts to any orientation or infinite height.</summary>
    public Action<ITemplateCanvas, SizeMm, TemplatePalette>? Draw { get; init; }
    /// <summary>For future imported templates: asset id of the background image/PDF page.</summary>
    public string? AssetId { get; init; }
    /// <summary>Cover templates paint the whole page and ignore the background colour.</summary>
    public bool IsCover => Category == TemplateCategory.Covers;

    public void Render(ITemplateCanvas canvas, SizeMm size, ArgbColor paper)
    {
        Draw?.Invoke(canvas, size, TemplatePalette.For(paper));
    }
}

public static class TemplateIds
{
    public const string Blank = "basic.blank";
    public const string Lined = "basic.lined";
    public const string LinedNarrow = "basic.lined.narrow";
    public const string LinedWide = "basic.lined.wide";
    public const string GridSmall = "basic.grid.small";
    public const string GridLarge = "basic.grid.large";
    public const string Dotted = "basic.dotted";
}

/// <summary>Registry of available templates. Built-ins are registered at startup; custom ones can be added later.</summary>
public static class TemplateRegistry
{
    private static readonly Dictionary<string, TemplateDefinition> _byId = new();
    private static readonly List<TemplateDefinition> _ordered = new();

    static TemplateRegistry()
    {
        foreach (var t in BuiltInTemplates.All()) Register(t);
    }

    public static IReadOnlyList<TemplateDefinition> All => _ordered;

    public static void Register(TemplateDefinition t)
    {
        if (_byId.TryAdd(t.Id, t)) _ordered.Add(t);
        else { _byId[t.Id] = t; _ordered[_ordered.FindIndex(x => x.Id == t.Id)] = t; }
    }

    public static TemplateDefinition Get(string? id) =>
        id is not null && _byId.TryGetValue(id, out var t) ? t : _byId[TemplateIds.Blank];

    public static IEnumerable<TemplateDefinition> InCategory(TemplateCategory c) => _ordered.Where(t => t.Category == c);
}
