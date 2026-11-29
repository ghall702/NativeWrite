using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;

namespace NativeWrite.Core.Document;

public enum ChangeKind { Content, Appearance, Structure, Settings, Metadata }

public readonly record struct DocumentChange(ChangeKind Kind, Page? Page);

/// <summary>Last viewed position, restored on reopen. Never affects content.</summary>
public sealed record ViewState(int PageIndex = 0, float Zoom = 0, float OffsetX = 0, float OffsetY = 0);

/// <summary>
/// In-memory note. Owns pages, settings and dirty tracking for incremental saving.
/// Must only be mutated on the UI thread; readers on other threads should take a
/// <see cref="Snapshot"/>.
/// </summary>
public sealed class NoteDocument
{
    public const int CurrentSchemaVersion = 1;

    private readonly List<Page> _pages = new();
    private readonly HashSet<Guid> _dirtyPages = new();

    public NoteDocument(Guid id, string title)
    {
        Id = id;
        Title = title;
        CreatedUtc = ModifiedUtc = DateTime.UtcNow;
    }

    public Guid Id { get; }
    public string Title { get; private set; }
    public DateTime CreatedUtc { get; init; }
    public DateTime ModifiedUtc { get; private set; }
    public Guid? FolderId { get; set; }
    public PageSettings Settings { get; private set; } = PageSettings.Default;
    public ViewState View { get; set; } = new();
    public IReadOnlyList<Page> Pages => _pages;
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>Set when page order/count or settings changed since the last save.</summary>
    public bool StructureDirty { get; private set; }
    public bool MetadataDirty { get; private set; }
    public bool IsDirty => StructureDirty || MetadataDirty || _dirtyPages.Count > 0;

    public event Action<DocumentChange>? Changed;

    public static NoteDocument CreateNew(string title, PageSettings settings)
    {
        var d = new NoteDocument(Guid.NewGuid(), title) { };
        d.Settings = settings;
        d._pages.Add(d.CreateBlankPage());
        d.StructureDirty = d.MetadataDirty = true;
        d._dirtyPages.Add(d._pages[0].Id);
        return d;
    }

    /// <summary>
    /// An annotation layer over an external document: one page per source page, each with an
    /// external background, fixed page set. Not dirty until the user writes.
    /// </summary>
    public static NoteDocument CreateAnnotationLayer(string title, IEnumerable<(SizeMm Size, string Key)> pages, ScrollDirection scroll = ScrollDirection.Vertical)
    {
        var d = new NoteDocument(Guid.NewGuid(), title)
        {
            Settings = PageSettings.Default with { AutoAddPages = false, Scroll = scroll },
        };
        foreach (var (size, key) in pages) d._pages.Add(Page.CreateExternal(size, key));
        if (d._pages.Count == 0) d._pages.Add(d.CreateBlankPage());
        return d;
    }

    /// <summary>Builds a document from persisted state without marking it dirty.</summary>
    public static NoteDocument Restore(Guid id, string title, DateTime created, DateTime modified,
        PageSettings settings, ViewState view, IEnumerable<Page> pages, Guid? folderId)
    {
        var d = new NoteDocument(id, title) { CreatedUtc = created };
        d.ModifiedUtc = modified;
        d.Settings = settings;
        d.View = view;
        d.FolderId = folderId;
        d._pages.AddRange(pages);
        if (d._pages.Count == 0) d._pages.Add(d.CreateBlankPage());
        return d;
    }

    public Page CreateBlankPage() =>
        new(Settings.Mode == PageMode.Infinite ? new SizeMm(Settings.PageSize.Width, Settings.PageSize.Height) : Settings.PageSize,
            Settings.DefaultTemplateId);

    public int IndexOf(Page p) => _pages.IndexOf(p);
    public Page? FindPage(Guid id) => _pages.Find(p => p.Id == id);

    // ---- Mutation primitives (used by commands) -------------------------------------------

    public void Rename(string title)
    {
        title = string.IsNullOrWhiteSpace(title) ? "Untitled note" : title.Trim();
        if (title == Title) return;
        Title = title;
        MetadataDirty = true;
        Touch(new DocumentChange(ChangeKind.Metadata, null));
    }

    internal void SetStrokes(Page page, System.Collections.Immutable.ImmutableList<Stroke> strokes)
    {
        page.Strokes = strokes;
        page.Touch();
        MarkPage(page, ChangeKind.Content);
    }

    internal void SetImages(Page page, System.Collections.Immutable.ImmutableList<ImageObject> images)
    {
        page.Images = images;
        page.Touch();
        MarkPage(page, ChangeKind.Content);
    }

    internal void SetTemplate(Page page, string templateId)
    {
        page.TemplateId = templateId;
        page.TouchAppearance();
        MarkPage(page, ChangeKind.Appearance);
    }

    internal void SetPageSize(Page page, SizeMm size)
    {
        page.Size = size;
        page.TouchAppearance();
        MarkPage(page, ChangeKind.Appearance);
        StructureDirty = true; // layout changes
    }

    internal void SetPageBackground(Page page, ArgbColor? color)
    {
        page.BackgroundOverride = color;
        page.TouchAppearance();
        MarkPage(page, ChangeKind.Appearance);
    }

    internal void InsertPage(int index, Page page)
    {
        _pages.Insert(Math.Clamp(index, 0, _pages.Count), page);
        _dirtyPages.Add(page.Id);
        StructureDirty = true;
        Touch(new DocumentChange(ChangeKind.Structure, page));
    }

    internal void RemovePageAt(int index)
    {
        var p = _pages[index];
        _pages.RemoveAt(index);
        _dirtyPages.Remove(p.Id);
        StructureDirty = true;
        Touch(new DocumentChange(ChangeKind.Structure, p));
    }

    internal void MovePage(int from, int to)
    {
        var p = _pages[from];
        _pages.RemoveAt(from);
        _pages.Insert(Math.Clamp(to, 0, _pages.Count), p);
        StructureDirty = true;
        Touch(new DocumentChange(ChangeKind.Structure, p));
    }

    internal void ApplySettings(PageSettings settings)
    {
        Settings = settings;
        StructureDirty = true;
        foreach (var p in _pages) p.TouchAppearance();
        Touch(new DocumentChange(ChangeKind.Settings, null));
    }

    private void MarkPage(Page page, ChangeKind kind)
    {
        _dirtyPages.Add(page.Id);
        Touch(new DocumentChange(kind, page));
    }

    private void Touch(DocumentChange change)
    {
        ModifiedUtc = DateTime.UtcNow;
        Changed?.Invoke(change);
    }

    /// <summary>
    /// Loads strokes that already exist in the source document (e.g. NativeWrite ink saved in a PDF)
    /// into a page without making the document dirty or adding an undo step.
    /// </summary>
    public void LoadExistingStrokes(Page page, IEnumerable<Stroke> strokes)
    {
        page.Strokes = page.Strokes.AddRange(strokes);
        page.Touch();
        Changed?.Invoke(new DocumentChange(ChangeKind.Content, page));
    }

    // ---- Persistence support ---------------------------------------------------------------

    /// <summary>
    /// Captures an immutable snapshot of everything that needs saving and clears dirty flags.
    /// Cheap: page content lists are immutable and shared.
    /// </summary>
    public DocumentSnapshot TakeSnapshot(bool includeAllPages = false)
    {
        var pages = _pages.Select((p, i) => new PageSnapshot(p.Id, i, p.Size, p.TemplateId, p.BackgroundOverride,
            p.Strokes, p.Images, p.Revision, includeAllPages || _dirtyPages.Contains(p.Id))).ToList();
        var snap = new DocumentSnapshot(Id, Title, CreatedUtc, ModifiedUtc, FolderId, Settings, View, pages,
            StructureDirty || includeAllPages, MetadataDirty || includeAllPages, SchemaVersion);
        _dirtyPages.Clear();
        StructureDirty = MetadataDirty = false;
        return snap;
    }

    /// <summary>Re-marks a failed snapshot as dirty so the next save retries it.</summary>
    public void RestoreDirty(DocumentSnapshot snap)
    {
        foreach (var p in snap.Pages) if (p.ContentDirty) _dirtyPages.Add(p.Id);
        StructureDirty |= snap.StructureDirty;
        MetadataDirty |= snap.MetadataDirty;
    }

    public void MarkAllDirty()
    {
        foreach (var p in _pages) _dirtyPages.Add(p.Id);
        StructureDirty = MetadataDirty = true;
    }
}

public sealed record PageSnapshot(Guid Id, int Ordinal, SizeMm Size, string TemplateId, ArgbColor? Background,
    System.Collections.Immutable.ImmutableList<Stroke> Strokes,
    System.Collections.Immutable.ImmutableList<ImageObject> Images, long Revision, bool ContentDirty);

public sealed record DocumentSnapshot(Guid Id, string Title, DateTime CreatedUtc, DateTime ModifiedUtc, Guid? FolderId,
    PageSettings Settings, ViewState View, IReadOnlyList<PageSnapshot> Pages, bool StructureDirty, bool MetadataDirty,
    int SchemaVersion);
