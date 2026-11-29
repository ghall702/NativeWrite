using System.Diagnostics;
using System.Numerics;
using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;
using NativeWrite.Pdf.Annotations;
using NativeWrite.Pdf.Documents;
using NativeWrite.Pdf.Editing;
using RectF = NativeWrite.Core.Geometry.RectF;
using NativeWrite.Pdf.Pdfium;
using NativeWrite.Pdf.Rendering;

namespace NativeWrite.Pdf;

/// <summary>A text character in page-display millimetres (top-left origin).</summary>
public readonly record struct PdfCharMm(char Ch, RectF Box);

public sealed record PdfSearchHit(int PageIndex, int CharIndex, int Length, IReadOnlyList<RectF> RectsMm);

public sealed record PdfLinkMm(RectF RectMm, int TargetPage, string? Uri);

/// <summary>
/// An open PDF in NativeWrite: the PDFium document (structure, text, annotations, saving) plus a
/// NativeWrite ink layer whose pages mirror the PDF's pages in page-relative millimetres. Opening
/// is lazy: only the first pages' sizes are read up front; NativeWrite ink stored in the PDF is
/// lifted into the layer page by page as pages are first shown.
/// </summary>
public sealed class PdfSession : IDisposable
{
    public const float MmPerPt = 25.4f / 72f;

    private readonly HashSet<long> _inkLoaded = new();
    private readonly object _inkLock = new();

    private PdfSession(PdfDocument doc)
    {
        Document = doc;
        var pages = doc.Pages.Select(p => (SizeOf(p), BackgroundKey(p.Key)));
        Layer = NoteDocument.CreateAnnotationLayer(doc.DisplayName, pages);
        Layer.TakeSnapshot(); // freshly opened: nothing to save yet
        _savedInk = InkSignature();
    }

    private long _savedInk;

    /// <summary>Identity of the current ink (stroke ids per page); view-setting changes don't count.</summary>
    private long InkSignature()
    {
        long h = 0;
        for (int i = 0; i < Layer.Pages.Count; i++)
            foreach (var s in Layer.Pages[i].Strokes) h += StrokeHash(s, Layer.Pages[i]);
        return h;
    }

    private static long StrokeHash(Stroke s, Page p) => (long)s.Id.GetHashCode() * 2654435761L ^ p.Id.GetHashCode();

    /// <summary>Puts ink that was already saved in the PDF into the layer without counting it as a change. UI thread.</summary>
    public void AdoptStoredInk(Page page, IReadOnlyList<Stroke> strokes)
    {
        Layer.LoadExistingStrokes(page, strokes);
        foreach (var s in strokes) _savedInk += StrokeHash(s, page);
    }

    public PdfDocument Document { get; }
    /// <summary>Ink layer; page i corresponds to PDF page i.</summary>
    public NoteDocument Layer { get; }
    public string? Path => Document.FilePath;
    public string Title => Document.DisplayName;
    public bool HasUnsavedChanges => InkSignature() != _savedInk || Document.IsDirty;
    public TimeSpan OpenTime { get; private set; }

    public static string BackgroundKey(long pageKey) => $"pdf:{pageKey}";

    public static SizeMm SizeOf(PageInfo p) => new(p.Width * MmPerPt, p.Height * MmPerPt);

    /// <summary>Opens a PDF for viewing (progressive page sizes for huge files).</summary>
    public static PdfSession Open(string path, string? password = null)
    {
        var sw = Stopwatch.StartNew();
        var doc = PdfDocument.Open(path, password, progressivePageSizes: true);
        var s = new PdfSession(doc) { OpenTime = sw.Elapsed };
        return s;
    }

    public static PdfSession OpenBytes(byte[] data, string name = "Document")
    {
        var sw = Stopwatch.StartNew();
        return new PdfSession(PdfDocument.OpenBytes(data, null, name)) { OpenTime = sw.Elapsed };
    }

    /// <summary>Refreshes layer page sizes once the background size scan has finished.</summary>
    public bool SyncPageSizes()
    {
        bool changed = false;
        var pages = Document.Pages;
        for (int i = 0; i < pages.Count && i < Layer.Pages.Count; i++)
        {
            var s = SizeOf(pages[i]);
            var lp = Layer.Pages[i];
            if (MathF.Abs(lp.Size.Width - s.Width) > 0.01f || MathF.Abs(lp.Size.Height - s.Height) > 0.01f)
            {
                new ResizePageCommand(lp, s).Do(Layer);
                changed = true;
            }
        }
        if (changed) Layer.TakeSnapshot();
        return changed;
    }

    /// <summary>
    /// Lifts NativeWrite ink stored in PDF page <paramref name="index"/> into the layer (once).
    /// Safe to call from any thread; returns the strokes found (caller adopts them on the UI thread).
    /// </summary>
    public IReadOnlyList<Stroke>? TakeStoredInk(int index)
    {
        var key = Document.GetPage(index).Key;
        lock (_inkLock) if (!_inkLoaded.Add(key)) return null;
        return InkAnnotationStore.Detach(Document, index);
    }

    // ---- Coordinates ---------------------------------------------------------------------------

    /// <summary>PDF user space → display millimetres for a page.</summary>
    public Matrix3x2 PdfToDisplayMm(int index)
    {
        var info = Document.GetPage(index);
        var m = Document.WithPage(index, page => InkAnnotationStore.DisplayMmToPdf(page, info));
        Matrix3x2.Invert(m, out var inv);
        return inv;
    }

    private static RectF ToMm(Editing.RectF r, Matrix3x2 m)
    {
        var a = Vector2.Transform(new Vector2(r.Left, r.Bottom), m);
        var b = Vector2.Transform(new Vector2(r.Right, r.Top), m);
        return RectF.FromLTRB(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y), MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y));
    }

    private static Editing.RectF ToPdf(RectF r, Matrix3x2 displayToPdf)
    {
        var a = Vector2.Transform(new Vector2(r.Left, r.Top), displayToPdf);
        var b = Vector2.Transform(new Vector2(r.Right, r.Bottom), displayToPdf);
        return new Editing.RectF(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y), MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y));
    }

    // ---- Text ----------------------------------------------------------------------------------

    public IReadOnlyList<PdfCharMm> GetChars(int index)
    {
        var m = PdfToDisplayMm(index);
        return Document.GetChars(index).Select(c => new PdfCharMm(c.Ch, ToMm(c.Box, m))).ToList();
    }

    public string GetText(int index, int start, int count) => Document.GetText(index, start, count);

    public IReadOnlyList<RectF> GetTextRectsMm(int index, int start, int count)
    {
        var m = PdfToDisplayMm(index);
        return Document.GetTextRects(index, start, count).Select(r => ToMm(r, m)).ToList();
    }

    /// <summary>Searches page by page in the background; hits stream to <paramref name="found"/>.</summary>
    public async Task<int> SearchAsync(string query, Action<PdfSearchHit> found, CancellationToken ct, int startPage = 0)
    {
        if (string.IsNullOrWhiteSpace(query)) return 0;
        int total = 0, n = Document.PageCount;
        await Task.Run(() =>
        {
            for (int k = 0; k < n && !ct.IsCancellationRequested; k++)
            {
                int i = (startPage + k) % n;
                var hits = Document.Search(i, query, priority: GatePriority.Background);
                if (hits.Count == 0) continue;
                var m = PdfToDisplayMm(i);
                foreach (var h in hits)
                {
                    total++;
                    found(new PdfSearchHit(i, h.CharIndex, h.Length, h.Rects.Select(r => ToMm(r, m)).ToList()));
                }
            }
        }, ct).ConfigureAwait(false);
        return total;
    }

    public IReadOnlyList<PdfLinkMm> GetLinks(int index)
    {
        var m = PdfToDisplayMm(index);
        return Document.GetLinks(index).Select(l => new PdfLinkMm(ToMm(l.Rect, m), l.TargetPage, l.Uri)).ToList();
    }

    public IReadOnlyList<OutlineItem> GetOutline() => Document.GetOutline();

    /// <summary>Highlight / underline / strike-through text as standard PDF markup annotations.</summary>
    public void AddTextMarkup(int index, MarkupKind kind, IReadOnlyList<RectF> rectsMm, ArgbColor color)
    {
        var info = Document.GetPage(index);
        var toPdf = Document.WithPage(index, page => InkAnnotationStore.DisplayMmToPdf(page, info));
        AnnotationEditor.AddMarkup(Document, index, kind, rectsMm.Select(r => ToPdf(r, toPdf)).ToList(), (color.R, color.G, color.B));
    }

    // ---- Saving ----------------------------------------------------------------------------------

    /// <summary>
    /// Saves ink and markup into the PDF (standard annotations, atomic replace). The ink stays
    /// editable in NativeWrite and in other PDF apps. <paramref name="path"/> null = same file.
    /// </summary>
    public void Save(string? path = null, bool becomeDocumentPath = true)
    {
        path ??= Document.FilePath ?? throw new InvalidOperationException("Choose where to save the PDF.");
        var written = WriteInk();
        try
        {
            Document.Save(path, new SaveOptions { BecomeDocumentPath = becomeDocumentPath });
        }
        finally
        {
            // Lift the ink back into the layer's ownership (the document in memory stays ink-free).
            foreach (var i in written) InkAnnotationStore.Detach(Document, i);
        }
        if (becomeDocumentPath) { Layer.TakeSnapshot(); _savedInk = InkSignature(); }
    }

    private List<int> WriteInk()
    {
        var written = new List<int>();
        for (int i = 0; i < Layer.Pages.Count && i < Document.PageCount; i++)
        {
            var strokes = Layer.Pages[i].Strokes;
            if (strokes.IsEmpty) continue;
            InkAnnotationStore.Write(Document, i, strokes);
            written.Add(i);
        }
        return written;
    }

    /// <summary>Exports a copy with the ink burned into the page content (prints and displays everywhere).</summary>
    public void ExportFlattened(string path)
    {
        var bytes = Document.SaveToBytes(new SaveOptions { BecomeDocumentPath = false });
        using var copy = PdfDocument.OpenBytes(bytes);
        for (int i = 0; i < Layer.Pages.Count && i < copy.PageCount; i++)
            InkAnnotationStore.Flatten(copy, i, Layer.Pages[i].Strokes);
        copy.Save(path, new SaveOptions { BecomeDocumentPath = false });
    }

    public void Dispose() => Document.Dispose();
}
