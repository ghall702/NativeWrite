using System.Numerics;
using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;
using NativeWrite.Export;
using NativeWrite.Pdf;
using NativeWrite.Pdf.Annotations;
using NativeWrite.Pdf.Editing;
using NativeWrite.Pdf.Rendering;
using RectF = NativeWrite.Core.Geometry.RectF;

namespace NativeWrite.Tests;

public class PdfTests
{
    /// <summary>A 2-page PDF (A4 portrait Cornell page with text, A4 landscape page) made by NativeWrite's exporter.</summary>
    private static string MakePdf()
    {
        var doc = NoteDocument.CreateNew("Fixture", PageSettings.Default with { DefaultTemplateId = "academic.cornell" });
        var u = new UndoManager(doc);
        var p2 = doc.CreateBlankPage();
        u.Execute(new InsertPageCommand(1, p2));
        u.Execute(new ResizePageCommand(p2, SizeMm.A4Landscape));
        var path = Path.Combine(TestUtil.TempDir(), "fixture.pdf");
        using (var fs = File.Create(path)) new PdfExporter(_ => null, null).Export(doc.TakeSnapshot(true), fs);
        return path;
    }

    [Fact]
    public void Opens_WithPhysicalPageSizes_AndRenders()
    {
        using var s = PdfSession.Open(MakePdf());
        Assert.Equal(2, s.Document.PageCount);
        Assert.Equal(2, s.Layer.Pages.Count);
        Assert.InRange(s.Layer.Pages[0].Size.Width, 209.5f, 210.5f);
        Assert.InRange(s.Layer.Pages[0].Size.Height, 296.5f, 297.5f);
        Assert.True(s.Layer.Pages[1].Size.IsLandscape);
        Assert.StartsWith("pdf:", s.Layer.Pages[0].ExternalBackground);
        Assert.False(s.Layer.Settings.AutoAddPages);
        Assert.False(s.HasUnsavedChanges);
        using var px = s.Document.RenderPage(0, 0.5);
        Assert.NotNull(px);
        Assert.InRange(px!.Width, 280, 320);
    }

    [Fact]
    public void Text_And_Search_AreInDisplayMillimetres()
    {
        using var s = PdfSession.Open(MakePdf());
        var chars = s.GetChars(0);
        Assert.Contains("Cues", new string(chars.Select(c => c.Ch).ToArray()));
        var hits = new List<PdfSearchHit>();
        int n = s.SearchAsync("Summary", hits.Add, CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal(2, n); // both pages use the Cornell template
        var r = hits.Single(h => h.PageIndex == 0).RectsMm[0];
        // "Summary" is drawn near the bottom of the page (y ≈ 297 - 55 + 7 mm).
        Assert.InRange(r.Center.Y, 240f, 255f);
        Assert.InRange(r.Left, 6f, 12f);
    }

    [Fact]
    public void Ink_SavesAsStandardAnnotations_AndReopensLosslessly()
    {
        var src = MakePdf();
        Guid id;
        string saved = Path.Combine(TestUtil.TempDir(), "annotated.pdf");
        using (var s = PdfSession.Open(src))
        {
            var stroke = TestUtil.Line(30, 40, 120, 60, n: 40);
            id = stroke.Id;
            new UndoManager(s.Layer).Execute(new ReplaceContentCommand("ink", s.Layer.Pages[0], addStrokes: new[] { stroke }));
            Assert.True(s.HasUnsavedChanges);
            s.Save(saved);
            Assert.False(s.HasUnsavedChanges);
            // The in-memory document stays ink-free: the layer owns the strokes.
            Assert.DoesNotContain(AnnotationEditor.List(s.Document, 0), a => a.Subtype == NativeWrite.Pdf.Pdfium.Native.AnnotInk);
        }

        // Another viewer's perspective: a standard Ink annotation where the stroke is.
        using (var other = NativeWrite.Pdf.Documents.PdfDocument.Open(saved))
        {
            var ink = AnnotationEditor.List(other, 0).Single(a => a.Subtype == NativeWrite.Pdf.Pdfium.Native.AnnotInk);
            Assert.Equal("", ink.Contents);   // no note → no comment bubble in Edge/Acrobat/Preview
            Assert.Equal("", ink.Author);
            const float k = 72f / 25.4f;
            Assert.InRange(ink.Rect.Left, 30 * k - 4, 30 * k + 2);
            Assert.InRange(ink.Rect.Top, (297 - 40) * k - 2, (297 - 40) * k + 4); // y flips: PDF origin is bottom-left
        }

        using (var re = PdfSession.Open(saved))
        {
            Assert.Empty(re.Layer.Pages[0].Strokes);
            var strokes = re.TakeStoredInk(0)!;
            var s = Assert.Single(strokes);
            Assert.Equal(id, s.Id);
            Assert.Equal(40, s.PointCount);
            Assert.True(s.HasPressure);
            Assert.InRange(s.Points[0].X, 29.99f, 30.01f);
            Assert.Null(re.TakeStoredInk(0)); // taken once
            re.AdoptStoredInk(re.Layer.Pages[0], strokes);
            Assert.False(re.HasUnsavedChanges, "ink already in the file is not a change");
            new UndoManager(re.Layer).Execute(new ReplaceContentCommand("more", re.Layer.Pages[0], addStrokes: new[] { TestUtil.Line(1, 1, 5, 5) }));
            Assert.True(re.HasUnsavedChanges);
            Assert.Empty(re.TakeStoredInk(1)!);
        }
    }

    [Fact]
    public async Task Autosave_WritesIntoTheSameFile_FromABackgroundThread()
    {
        // A worksheet in a synced folder: annotate, save in place, reopen elsewhere and see the ink.
        var path = Path.Combine(TestUtil.TempDir(), "worksheet.pdf");
        File.Copy(MakePdf(), path);
        using (var s = PdfSession.Open(path))
        {
            Assert.True(s.CanSaveInPlace);
            new UndoManager(s.Layer).Execute(new ReplaceContentCommand("ink", s.Layer.Pages[0], addStrokes: new[] { TestUtil.Line(20, 20, 90, 30) }));
            var snap = s.CaptureForSave()!;
            // More writing after the snapshot is not lost: it stays unsaved for the next autosave.
            new UndoManager(s.Layer).Execute(new ReplaceContentCommand("more", s.Layer.Pages[1], addStrokes: new[] { TestUtil.Line(10, 10, 40, 40) }));
            await Task.Run(() => s.Save(snap, checkDisk: true));
            Assert.True(s.HasUnsavedChanges);
            s.Save(s.CaptureForSave()!, checkDisk: true);
            Assert.False(s.HasUnsavedChanges);
            Assert.False(s.ChangedOnDisk());
        }
        using var other = NativeWrite.Pdf.Documents.PdfDocument.Open(path);
        Assert.Single(AnnotationEditor.List(other, 0), a => a.Subtype == NativeWrite.Pdf.Pdfium.Native.AnnotInk);
        Assert.Single(AnnotationEditor.List(other, 1), a => a.Subtype == NativeWrite.Pdf.Pdfium.Native.AnnotInk);
    }

    [Fact]
    public void Autosave_NeverOverwritesAVersionChangedElsewhere()
    {
        // OneDrive brings in a newer copy from another computer while the PDF is open here.
        var path = Path.Combine(TestUtil.TempDir(), "synced.pdf");
        File.Copy(MakePdf(), path);
        using var s = PdfSession.Open(path);
        new UndoManager(s.Layer).Execute(new ReplaceContentCommand("ink", s.Layer.Pages[0], addStrokes: new[] { TestUtil.Line(20, 20, 90, 30) }));
        var otherDevice = File.ReadAllBytes(path).Concat(new byte[] { (byte)'\n' }).ToArray();
        File.WriteAllBytes(path, otherDevice);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        Assert.True(s.ChangedOnDisk());
        Assert.Throws<PdfChangedOnDiskException>(() => s.Save(s.CaptureForSave()!, checkDisk: true));
        Assert.Equal(otherDevice, File.ReadAllBytes(path)); // untouched
        Assert.True(s.HasUnsavedChanges);

        // The user chose "Replace".
        s.AcceptDiskVersion();
        s.Save(s.CaptureForSave()!, checkDisk: true);
        Assert.False(s.HasUnsavedChanges);
    }

    [Fact]
    public void Autosave_WaitsWhileStoredInkIsBeingLifted()
    {
        var path = Path.Combine(TestUtil.TempDir(), "lift.pdf");
        using (var s = PdfSession.Open(MakePdf()))
        {
            new UndoManager(s.Layer).Execute(new ReplaceContentCommand("ink", s.Layer.Pages[0], addStrokes: new[] { TestUtil.Line(20, 20, 90, 30) }));
            s.Save(path);
        }
        using var re = PdfSession.Open(path);
        var snapBefore = re.CaptureForSave()!;
        var strokes = re.TakeStoredInk(0)!;             // render thread lifts page 1's ink…
        Assert.Null(re.CaptureForSave());               // …so nothing may be saved until the UI adopts it
        Assert.Throws<PdfSaveRetryException>(() => re.Save(snapBefore)); // an older snapshot would drop that ink
        re.AdoptStoredInk(re.Layer.Pages[0], strokes);
        re.Save(re.CaptureForSave()!);
        using var other = NativeWrite.Pdf.Documents.PdfDocument.Open(path);
        Assert.Single(AnnotationEditor.List(other, 0), a => a.Subtype == NativeWrite.Pdf.Pdfium.Native.AnnotInk);
    }

    [Fact]
    public void WorkOnACopy_NeverTouchesTheMaster()
    {
        var dir = TestUtil.TempDir();
        var master = Path.Combine(dir, "Master.pdf");
        File.Copy(MakePdf(), master);
        var before = File.ReadAllBytes(master);
        var copy = Path.Combine(dir, "Master (copy).pdf");
        using (var s = PdfSession.Open(master))
        {
            s.RedirectSavesTo(copy);                                   // instant: before the copy exists
            Assert.True(s.CanSaveInPlace);
            Assert.Equal("Master (copy)", s.Title);
            new UndoManager(s.Layer).Execute(new ReplaceContentCommand("ink", s.Layer.Pages[0], addStrokes: new[] { TestUtil.Line(20, 20, 90, 30) }));
            s.Save(s.CaptureForSave()!, checkDisk: true);              // an autosave racing ahead of the copy
            s.WriteCopy();                                             // then the background copy: must not clobber it
            Assert.Equal(copy, s.Path);
        }
        Assert.Equal(before, File.ReadAllBytes(master));
        using var other = NativeWrite.Pdf.Documents.PdfDocument.Open(copy);
        Assert.Single(AnnotationEditor.List(other, 0), a => a.Subtype == NativeWrite.Pdf.Pdfium.Native.AnnotInk);
    }

    [Fact]
    public void ViewingPagesWithoutStoredInk_NeverBlocksSaving()
    {
        // Regression: every page shown was marked "ink loading" even when it had no saved ink,
        // so autosave waited forever and Save failed — changes never reached the PDF.
        var path = Path.Combine(TestUtil.TempDir(), "plain.pdf");
        File.Copy(MakePdf(), path);
        using (var s = PdfSession.Open(path))
        {
            Assert.Empty(s.TakeStoredInk(0)!);   // the renderer looks at page 1: nothing stored
            Assert.Empty(s.TakeStoredInk(1)!);
            new UndoManager(s.Layer).Execute(new ReplaceContentCommand("ink", s.Layer.Pages[0], addStrokes: new[] { TestUtil.Line(20, 20, 90, 30) }));
            var snap = s.CaptureForSave();
            Assert.NotNull(snap);
            s.Save(snap!, checkDisk: true);
            Assert.False(s.HasUnsavedChanges);
        }
        using (var re = PdfSession.Open(path))
        {
            var strokes = re.TakeStoredInk(0)!;   // reopened: the ink comes back
            Assert.Single(strokes);
            re.AdoptStoredInk(re.Layer.Pages[0], strokes);
            Assert.NotNull(re.CaptureForSave());
        }
    }

    [Fact]
    public void ReadOnlyPdf_IsNotSavedInPlace()
    {
        var path = Path.Combine(TestUtil.TempDir(), "readonly.pdf");
        File.Copy(MakePdf(), path);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            using var s = PdfSession.Open(path);
            Assert.False(s.CanSaveInPlace);
        }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
    }

    [Fact]
    public void RotatedPages_KeepInkWhereItWasDrawn()
    {
        var src = MakePdf();
        var rotated = Path.Combine(TestUtil.TempDir(), "rotated.pdf");
        using (var d = NativeWrite.Pdf.Documents.PdfDocument.Open(src))
        {
            d.WithPage(0, page => { NativeWrite.Pdf.Pdfium.Native.FPDFPage_SetRotation(page, 1); return 0; });
            d.InvalidatePageHandles(0);
            d.MarkDirty();
            d.Save(rotated, new NativeWrite.Pdf.Documents.SaveOptions { BecomeDocumentPath = false });
        }
        using var s = PdfSession.Open(rotated);
        s.SyncPageSizes();
        Assert.True(s.Layer.Pages[0].Size.IsLandscape, "90° rotation swaps the displayed size");
        var stroke = TestUtil.Line(20, 20, 60, 30);
        new UndoManager(s.Layer).Execute(new ReplaceContentCommand("ink", s.Layer.Pages[0], addStrokes: new[] { stroke }));
        var outPath = Path.Combine(TestUtil.TempDir(), "rotated-ink.pdf");
        s.Save(outPath, becomeDocumentPath: false);

        using var re = PdfSession.Open(outPath);
        // PDFium's own display mapping of the saved annotation must land on the drawn spot.
        var ink = AnnotationEditor.List(re.Document, 0).Single(a => a.Subtype == NativeWrite.Pdf.Pdfium.Native.AnnotInk);
        var toMm = re.PdfToDisplayMm(0);
        var a = Vector2.Transform(new Vector2(ink.Rect.Left, ink.Rect.Bottom), toMm);
        var b = Vector2.Transform(new Vector2(ink.Rect.Right, ink.Rect.Top), toMm);
        var shown = RectF.FromLTRB(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y), MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y));
        Assert.InRange(shown.Left, 18f, 21f);
        Assert.InRange(shown.Top, 18f, 21f);
        Assert.InRange(shown.Right, 59f, 62f);
    }

    [Fact]
    public void TextMarkup_UsesStandardHighlightAnnotations()
    {
        using var s = PdfSession.Open(MakePdf());
        var hits = new List<PdfSearchHit>();
        s.SearchAsync("Notes", hits.Add, CancellationToken.None).GetAwaiter().GetResult();
        s.AddTextMarkup(0, MarkupKind.Highlight, hits[0].RectsMm, ArgbColor.FromRgb(0xFFE14D));
        Assert.True(s.Document.IsDirty);
        Assert.Contains(AnnotationEditor.List(s.Document, 0), a => a.Kind == "Highlight");
        s.Document.Undo.UndoLast();
        Assert.DoesNotContain(AnnotationEditor.List(s.Document, 0), a => a.Kind == "Highlight");
    }

    [Fact]
    public void FlattenedExport_BurnsInkIntoPageContent()
    {
        using var s = PdfSession.Open(MakePdf());
        var thick = TestUtil.Line(20, 150, 190, 150, n: 30, tool: ToolKind.Marker, width: 6f);
        new UndoManager(s.Layer).Execute(new ReplaceContentCommand("ink", s.Layer.Pages[0], addStrokes: new[] { thick }));
        var flat = Path.Combine(TestUtil.TempDir(), "flat.pdf");
        s.ExportFlattened(flat);
        using var re = PdfSession.Open(flat);
        Assert.Empty(re.TakeStoredInk(0)!);
        Assert.DoesNotContain(AnnotationEditor.List(re.Document, 0), a => a.Subtype == NativeWrite.Pdf.Pdfium.Native.AnnotInk);
        // The ink is page content now: dark pixels across the middle of the rendered page.
        using var px = re.Document.RenderPage(0, 1.0)!;
        int y = (int)(150 / PdfSession.MmPerPt), dark = 0;
        var span = px.Span;
        for (int x = 0; x < px.Width; x++)
        {
            int o = y * px.Stride + x * 4;
            if (span[o] < 80 && span[o + 1] < 80 && span[o + 2] < 80) dark++;
        }
        Assert.True(dark > px.Width / 2, $"{dark} dark pixels");
    }

    [Fact]
    public void LargeDocument_OpensProgressively()
    {
        // 600-page document built by the exporter; opening must not touch every page.
        var doc = NoteDocument.CreateNew("Big", PageSettings.Default with { DefaultTemplateId = "basic.lined" });
        var u = new UndoManager(doc);
        for (int i = 1; i < 600; i++) u.Execute(new InsertPageCommand(i, doc.CreateBlankPage()));
        var path = Path.Combine(TestUtil.TempDir(), "big.pdf");
        using (var fs = File.Create(path)) new PdfExporter(_ => null, null).Export(doc.TakeSnapshot(true), fs);
        using var s = PdfSession.Open(path);
        Assert.Equal(600, s.Layer.Pages.Count);
        Assert.True(s.OpenTime < TimeSpan.FromSeconds(2), $"open took {s.OpenTime.TotalMilliseconds} ms");
    }

    [Fact]
    public void DocumentKind_IsDetectedByContent()
    {
        var pdf = MakePdf();
        Assert.Equal(DocumentKind.Pdf, DocumentTypes.Detect(pdf));
        var renamed = Path.ChangeExtension(pdf, ".bin");
        File.Copy(pdf, renamed);
        Assert.Equal(DocumentKind.Pdf, DocumentTypes.Detect(renamed));

        var dir = TestUtil.TempDir();
        var lib = new NativeWrite.Storage.NoteLibrary(dir);
        string note; using (var f = lib.CreateNote(null, "n", PageSettings.Default, out _)) note = f.Path;
        Assert.Equal(DocumentKind.Notebook, DocumentTypes.Detect(note));

        var pptx = Path.Combine(dir, "deck.pptx");
        using (var z = System.IO.Compression.ZipFile.Open(pptx, System.IO.Compression.ZipArchiveMode.Create))
            using (var w = new StreamWriter(z.CreateEntry("ppt/presentation.xml").Open())) w.Write("<p:presentation/>");
        Assert.Equal(DocumentKind.Presentation, DocumentTypes.Detect(pptx));
        Assert.Equal(DocumentKind.Presentation, DocumentTypes.FromExtension("x.PPSX"));
        Assert.Equal(DocumentKind.Unknown, DocumentTypes.Detect(Path.Combine(dir, "missing.docx")));
    }
}
