using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Imaging;
using NativeWrite.Core.Ink;
using NativeWrite.Export;
using NativeWrite.Present.Engine;

namespace NativeWrite.Present.Annotations;

/// <summary>
/// Live slide-show annotations: one ink page per slide, keyed by the slide's stable id, in
/// slide-relative millimetres (so ink stays put across window sizes, zoom and displays). The
/// presentation itself is never modified unless the user explicitly commits ink to a slide.
/// </summary>
public sealed class SlideAnnotations
{
    public const float MmPerPt = 25.4f / 72f;
    private readonly Dictionary<ulong, Page> _bySlide = new();
    private List<ulong> _order = new();

    public SlideAnnotations(string title, IReadOnlyList<ulong> slideIds, double slideWidthPt, double slideHeightPt)
    {
        Title = title;
        SlideSize = new SizeMm((float)(slideWidthPt * MmPerPt), (float)(slideHeightPt * MmPerPt));
        Layer = Build(slideIds);
    }

    public string Title { get; }
    public SizeMm SlideSize { get; private set; }
    /// <summary>Ink document: page i ↔ the i-th slide.</summary>
    public NoteDocument Layer { get; private set; }
    /// <summary>Temporarily hide all annotations without deleting them.</summary>
    public bool Hidden { get; set; }
    public bool HasInk => Layer.Pages.Any(p => !p.Strokes.IsEmpty);
    public event Action? LayerReplaced;

    public static string BackgroundKey(ulong slideId) => $"slide:{slideId}";

    private NoteDocument Build(IReadOnlyList<ulong> ids)
    {
        _order = ids.ToList();
        var doc = NoteDocument.CreateAnnotationLayer(Title, ids.Select(id => (SlideSize, BackgroundKey(id))), ScrollDirection.Horizontal);
        for (int i = 0; i < ids.Count; i++)
        {
            if (_bySlide.TryGetValue(ids[i], out var old) && !old.Strokes.IsEmpty)
                doc.LoadExistingStrokes(doc.Pages[i], old.Strokes);
            _bySlide[ids[i]] = doc.Pages[i];
        }
        doc.TakeSnapshot();
        return doc;
    }

    /// <summary>Follows slide insertions, deletions and reordering; ink stays with its slide.</summary>
    public void Sync(IReadOnlyList<ulong> slideIds, double slideWidthPt, double slideHeightPt)
    {
        var size = new SizeMm((float)(slideWidthPt * MmPerPt), (float)(slideHeightPt * MmPerPt));
        if (slideIds.SequenceEqual(_order) && size == SlideSize) return;
        // Remember current strokes (they may have changed since the last build).
        for (int i = 0; i < _order.Count && i < Layer.Pages.Count; i++) _bySlide[_order[i]] = Layer.Pages[i];
        SlideSize = size;
        Layer = Build(slideIds);
        LayerReplaced?.Invoke();
    }

    public int IndexOf(ulong slideId) => _order.IndexOf(slideId);
    public Page? PageFor(ulong slideId) => IndexOf(slideId) is var i and >= 0 ? Layer.Pages[i] : null;

    public IDocumentCommand? ClearSlideCommand(int index) =>
        index >= 0 && index < Layer.Pages.Count && !Layer.Pages[index].Strokes.IsEmpty
            ? new ReplaceContentCommand("Clear slide annotations", Layer.Pages[index], removeStrokes: Layer.Pages[index].Strokes.ToList())
            : null;

    public IDocumentCommand? ClearAllCommand()
    {
        var cmds = Layer.Pages.Where(p => !p.Strokes.IsEmpty)
            .Select(p => (IDocumentCommand)new ReplaceContentCommand("Clear", p, removeStrokes: p.Strokes.ToList())).ToList();
        return cmds.Count == 0 ? null : new CompositeCommand("Clear all annotations", cmds);
    }

    // ---- Committing into the presentation ------------------------------------------------------

    /// <summary>Strokes of one slide as the JSON nwdeck_commit_ink expects (slide points).</summary>
    public static string StrokesJson(IEnumerable<Stroke> strokes)
    {
        var arr = new JsonArray();
        foreach (var s in strokes)
        {
            float k = 1f / MmPerPt;
            var pts = new JsonArray();
            foreach (var p in s.Points) pts.Add(new JsonArray(Math.Round(p.X * k, 2), Math.Round(p.Y * k, 2), s.HasPressure ? Math.Round(p.Pressure, 3) : -1));
            var c = s.Style.Color;
            int alpha = (int)Math.Round(c.A * Math.Clamp(s.Style.Opacity, 0, 1));
            arr.Add(new JsonObject
            {
                ["mode"] = s.Style.Tool == ToolKind.Highlighter ? "highlighter" : "pen",
                ["color"] = new JsonArray(c.R, c.G, c.B, alpha),
                ["width"] = Math.Round(s.Style.WidthMm * k, 2),
                ["points"] = pts,
            });
        }
        return arr.ToJsonString();
    }

    /// <summary>
    /// Permanently inserts this slide's annotations into the presentation as editable ink shapes,
    /// then removes them from the temporary layer. Returns an undo command for the layer part.
    /// </summary>
    public IDocumentCommand? CommitToPresentation(DeckEngine engine, int slideIndex)
    {
        if (slideIndex < 0 || slideIndex >= Layer.Pages.Count) return null;
        var page = Layer.Pages[slideIndex];
        if (page.Strokes.IsEmpty) return null;
        engine.CommitInk(slideIndex, StrokesJson(page.Strokes));
        return new ReplaceContentCommand("Insert annotations into slide", page, removeStrokes: page.Strokes.ToList());
    }

    // ---- Export ----------------------------------------------------------------------------------

    /// <summary>
    /// A notebook copy: each slide rendered as a locked full-page image with its ink on top.
    /// Returns the document plus PNG assets by id (the caller stores them in a .nwnote).
    /// </summary>
    public (NoteDocument Doc, Dictionary<string, byte[]> Assets) BuildNotebook(DeckSnapshot snap, int renderWidth = 1920)
    {
        int w = renderWidth, h = (int)Math.Round(renderWidth * snap.SlideHeightPt / Math.Max(1, snap.SlideWidthPt));
        var assets = new Dictionary<string, byte[]>();
        var pages = new List<Page>();
        for (int i = 0; i < Layer.Pages.Count && i < snap.SlideCount; i++)
        {
            var rgba = snap.Render(i, w, h) ?? new byte[w * h * 4];
            var png = EncodePng(rgba, w, h);
            var id = Storage.HashAsset(png);
            assets[id] = png;
            var img = new ImageObject { AssetId = id, Bounds = new RectF(0, 0, SlideSize.Width, SlideSize.Height), Locked = true, PixelWidth = w, PixelHeight = h };
            pages.Add(Page.Restore(Guid.NewGuid(), SlideSize, Core.Templates.TemplateIds.Blank, null, Layer.Pages[i].Strokes, new[] { img }));
        }
        var doc = NoteDocument.Restore(Guid.NewGuid(), Title + " (annotated)", DateTime.UtcNow, DateTime.UtcNow,
            PageSettings.Default with { Orientation = PageOrientation.Landscape, Scroll = ScrollDirection.Vertical, AutoAddPages = false },
            new ViewState(), pages, null);
        doc.MarkAllDirty();
        return (doc, assets);
    }

    /// <summary>Annotated PDF: each slide as a page (slide image + vector ink), at the slide's own size.</summary>
    public void ExportPdf(DeckSnapshot snap, Stream output, int renderWidth = 1920)
    {
        var (doc, assets) = BuildNotebook(snap, renderWidth);
        int w = renderWidth, h = (int)Math.Round(renderWidth * snap.SlideHeightPt / Math.Max(1, snap.SlideWidthPt));
        // Slide pixels come straight from the renderer (no image decoder needed).
        var exporter = new PdfExporter(id => assets.TryGetValue(id, out var b) ? (Encoding.UTF8.GetBytes(id), "nw/raw") : null,
            new RawSlideDecoder(snap, w, h, assets.Keys.ToList()));
        exporter.Export(doc.TakeSnapshot(true), output);
    }

    private static byte[] EncodePng(byte[] rgba, int w, int h)
    {
        // nwdeck renders premultiplied RGBA; slides are opaque, so swap to BGRA for the encoder.
        var bgra = new byte[rgba.Length];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            bgra[i] = rgba[i + 2]; bgra[i + 1] = rgba[i + 1]; bgra[i + 2] = rgba[i]; bgra[i + 3] = 255;
        }
        using var ms = new MemoryStream();
        PngEncoder.EncodeBgra(ms, bgra, w, h, w * 4);
        return ms.ToArray();
    }

    /// <summary>Supplies slide pixels to the PDF exporter by re-rendering (asset id → slide index).</summary>
    private sealed class RawSlideDecoder(DeckSnapshot snap, int w, int h, List<string> order) : IImageDecoder
    {
        public DecodedImage? Decode(byte[] data)
        {
            var id = Encoding.UTF8.GetString(data);
            int index = order.IndexOf(id);
            if (index < 0) return null;
            var rgba = snap.Render(index, w, h);
            if (rgba is null) return null;
            for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
            return new DecodedImage(w, h, rgba);
        }
    }

    internal static class Storage
    {
        public static string HashAsset(byte[] data) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data));
    }
}
