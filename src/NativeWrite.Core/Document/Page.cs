using System.Collections.Immutable;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;

namespace NativeWrite.Core.Document;

/// <summary>
/// A page: size in millimetres, a paper template, images (beneath) and ink strokes (above).
/// Content collections are immutable so a snapshot can be handed to background work for free.
/// Mutations go through <see cref="NoteDocument"/> commands so undo, dirty tracking and
/// rendering caches stay consistent.
/// </summary>
public sealed class Page
{
    public Page(Guid id, SizeMm size, string templateId)
    {
        Id = id;
        Size = size;
        TemplateId = templateId;
    }

    public Page(SizeMm size, string templateId) : this(Guid.NewGuid(), size, templateId) { }

    public Guid Id { get; }
    public SizeMm Size { get; internal set; }
    public string TemplateId { get; internal set; }
    public ImmutableList<Stroke> Strokes { get; internal set; } = ImmutableList<Stroke>.Empty;
    public ImmutableList<ImageObject> Images { get; internal set; } = ImmutableList<ImageObject>.Empty;
    /// <summary>Optional page-specific background (null = use document background).</summary>
    public ArgbColor? BackgroundOverride { get; internal set; }

    /// <summary>Monotonic content revision; renderers use it to invalidate caches.</summary>
    public long Revision { get; private set; }
    /// <summary>Incremented only for template/size/background changes.</summary>
    public long AppearanceRevision { get; private set; }

    /// <summary>True when the page has no ink and no images.</summary>
    public bool IsEmpty => Strokes.IsEmpty && Images.IsEmpty;

    internal void Touch() => Revision++;
    internal void TouchAppearance() { AppearanceRevision++; Revision++; }

    public RectF ContentBounds
    {
        get
        {
            RectF r = RectF.Empty; bool any = false;
            foreach (var s in Strokes) { r = any ? r.Union(s.Bounds) : s.Bounds; any = true; }
            foreach (var i in Images) { r = any ? r.Union(i.Bounds) : i.Bounds; any = true; }
            return r;
        }
    }

    /// <summary>Deep-ish copy with new ids (strokes/images are immutable so they are shared, re-identified).</summary>
    public Page Duplicate()
    {
        var p = new Page(Size, TemplateId) { BackgroundOverride = BackgroundOverride };
        p.Strokes = Strokes.Select(s => new Stroke(Guid.NewGuid(), s.Style, s.PointArray, s.HasPressure)).ToImmutableList();
        p.Images = Images.Select(i => i with { Id = Guid.NewGuid() }).ToImmutableList();
        return p;
    }

    /// <summary>Creates a page that adopts persisted content (used by storage).</summary>
    public static Page Restore(Guid id, SizeMm size, string templateId, ArgbColor? background,
        IEnumerable<Stroke> strokes, IEnumerable<ImageObject> images, long revision = 0)
    {
        var p = new Page(id, size, templateId)
        {
            BackgroundOverride = background,
            Strokes = strokes.ToImmutableList(),
            Images = images.ToImmutableList(),
        };
        p.Revision = revision;
        return p;
    }
}
