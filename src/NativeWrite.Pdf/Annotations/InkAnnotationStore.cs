using System.Numerics;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Serialization;
using NativeWrite.Pdf.Documents;
using NativeWrite.Pdf.Pdfium;
using static NativeWrite.Pdf.Pdfium.Native;

namespace NativeWrite.Pdf.Annotations;

/// <summary>
/// Saves NativeWrite handwriting into PDFs as standard, interoperable Ink annotations and reads it
/// back losslessly. Each stroke becomes one /Ink annotation with:
///  • /InkList — the centre line in PDF space (other viewers can select, move and edit it),
///  • an appearance stream holding NativeWrite's filled pressure outline (looks identical everywhere),
///  • /CA opacity, /C colour, /BS width, /NM = stroke id,
///  • /NWInk — NativeWrite's raw samples (PageCodec, base64) in page-display millimetres, so
///    pressure, tilt and timing survive a save/reopen cycle exactly.
/// Coordinates are page-relative: display space (rotation applied, top-left origin, mm) ↔ PDF
/// user space via PDFium's device mapping, so rotation and crop boxes are handled correctly.
/// </summary>
public static unsafe class InkAnnotationStore
{
    public const string RawKey = "NWInk";
    private const float MmPerPt = 25.4f / 72f;
    private const int FillModeWinding = 2; // FPDF_FILLMODE_WINDING

    /// <summary>Affine map from display millimetres (top-left origin) to PDF user space.</summary>
    internal static Matrix3x2 DisplayMmToPdf(IntPtr page, PageInfo info)
    {
        int w = (int)MathF.Ceiling(info.Width * 16), h = (int)MathF.Ceiling(info.Height * 16);
        double x0, y0, x1, y1, x2, y2;
        FPDF_DeviceToPage(page, 0, 0, w, h, 0, 0, 0, &x0, &y0);
        FPDF_DeviceToPage(page, 0, 0, w, h, 0, w, 0, &x1, &y1);
        FPDF_DeviceToPage(page, 0, 0, w, h, 0, 0, h, &x2, &y2);
        // Device units are 1/16 pt; display mm → device: × (16 / MmPerPt).
        float k = 16f / MmPerPt;
        var ex = new Vector2((float)(x1 - x0), (float)(y1 - y0)) / w;   // PDF delta per device unit along x
        var ey = new Vector2((float)(x2 - x0), (float)(y2 - y0)) / h;
        return new Matrix3x2(ex.X * k, ex.Y * k, ey.X * k, ey.Y * k, (float)x0, (float)y0);
    }

    /// <summary>
    /// Removes NativeWrite ink annotations from the in-memory page and returns them as strokes.
    /// The file on disk is untouched; the document is pinned so it is not reloaded from disk.
    /// Annotations made by other apps stay in the PDF and are rendered by PDFium as usual.
    /// </summary>
    public static List<Stroke> Detach(PdfDocument doc, int pageIndex)
    {
        var strokes = new List<Stroke>();
        doc.WithPage(pageIndex, page =>
        {
            for (int i = FPDFPage_GetAnnotCount(page) - 1; i >= 0; i--)
            {
                var a = FPDFPage_GetAnnot(page, i);
                if (a == IntPtr.Zero) continue;
                string raw;
                try
                {
                    if (FPDFAnnot_GetSubtype(a) != AnnotInk) continue;
                    raw = Editing.AnnotationEditor.GetString(a, RawKey);
                }
                finally { FPDFPage_CloseAnnot(a); }
                if (raw.Length == 0) continue;
                try
                {
                    var (s, _) = PageCodec.Decode(Convert.FromBase64String(raw));
                    strokes.InsertRange(0, s);
                    FPDFPage_RemoveAnnot(page, i);
                    doc.PinnedInMemory = true;
                }
                catch (FormatException) { /* foreign or damaged data: leave the annotation alone */ }
                catch (InvalidDataException) { }
            }
            return 0;
        });
        return strokes;
    }

    /// <summary>Writes strokes as Ink annotations on the in-memory page (no undo entry). Returns their count.</summary>
    public static int Write(PdfDocument doc, int pageIndex, IReadOnlyList<Stroke> strokes)
    {
        if (strokes.Count == 0) return 0;
        var info = doc.GetPage(pageIndex);
        return doc.WithPage(pageIndex, page =>
        {
            var m = DisplayMmToPdf(page, info);
            int n = 0;
            foreach (var s in strokes)
            {
                var a = FPDFPage_CreateAnnot(page, AnnotInk);
                if (a == IntPtr.Zero) continue;
                try
                {
                    WriteOne(page, a, s, m);
                    n++;
                }
                finally { FPDFPage_CloseAnnot(a); }
            }
            return n;
        });
    }

    private static void WriteOne(IntPtr page, IntPtr a, Stroke s, Matrix3x2 m)
    {
        var c = s.Style.Color;
        var outline = s.Outline;
        float alpha = Math.Clamp(outline.Opacity * (c.A / 255f), 0f, 1f);
        FPDFAnnot_SetColor(a, AnnotColor, c.R, c.G, c.B, (uint)MathF.Round(alpha * 255));
        float scale = MathF.Sqrt(MathF.Abs(m.M11 * m.M22 - m.M12 * m.M21));
        FPDFAnnot_SetBorder(a, 0, 0, s.Style.WidthMm * scale);
        FPDFAnnot_SetFlags(a, 4); // Print

        // Centre line for interoperability.
        var pts = new FsPointF[s.PointCount];
        var raw = s.Points;
        for (int i = 0; i < pts.Length; i++)
        {
            var p = Vector2.Transform(raw[i].Position, m);
            pts[i] = new FsPointF(p.X, p.Y);
        }
        fixed (FsPointF* pp = pts) FPDFAnnot_AddInkStroke(a, pp, (nuint)pts.Length);

        // Rect from the outline bounds (includes stroke width).
        var b = outline.Bounds.Transform(m);
        var rect = new FsRectF(b.Left - 1, b.Bottom + 1, b.Right + 1, b.Top - 1);
        FPDFAnnot_SetRect(a, &rect);

        // Appearance: the exact filled outline NativeWrite draws (non-zero winding).
        var poly = outline.Polygon;
        if (poly.Length >= 3)
        {
            var p0 = Vector2.Transform(poly[0], m);
            var path = FPDFPageObj_CreateNewPath(p0.X, p0.Y);
            for (int i = 1; i < poly.Length; i++)
            {
                var p = Vector2.Transform(poly[i], m);
                FPDFPath_LineTo(path, p.X, p.Y);
            }
            FPDFPath_Close(path);
            FPDFPageObj_SetFillColor(path, c.R, c.G, c.B, (uint)MathF.Round(alpha * 255));
            FPDFPath_SetDrawMode(path, FillModeWinding, 0);
            FPDFAnnot_AppendObject(a, path);
        }

        SetString(a, "NM", s.Id.ToString());
        // No /Contents or /T: viewers (Edge, Acrobat, Preview) show a comment bubble for
        // annotations that carry a note, which cluttered every stroke. Plain ink only.
        SetString(a, RawKey, Convert.ToBase64String(PageCodec.Encode(new[] { s }, Array.Empty<NativeWrite.Core.Document.ImageObject>())));
    }

    private static void SetString(IntPtr annot, string key, string value)
    {
        var k = PdfStrings.Utf8Z(key);
        var v = (value + "\0").ToCharArray();
        fixed (byte* pk = k)
        fixed (char* pv = v)
            FPDFAnnot_SetStringValue(annot, pk, pv);
    }

    /// <summary>
    /// Flattens strokes into the page content as filled paths (for "export flattened PDF"): the ink
    /// becomes part of the page in every viewer and printer, and is no longer an annotation.
    /// </summary>
    public static void Flatten(PdfDocument doc, int pageIndex, IReadOnlyList<Stroke> strokes)
    {
        if (strokes.Count == 0) return;
        var info = doc.GetPage(pageIndex);
        doc.WithPage(pageIndex, page =>
        {
            var m = DisplayMmToPdf(page, info);
            foreach (var s in strokes)
            {
                var poly = s.Outline.Polygon;
                if (poly.Length < 3) continue;
                var c = s.Style.Color;
                float alpha = Math.Clamp(s.Outline.Opacity * (c.A / 255f), 0f, 1f);
                var p0 = Vector2.Transform(poly[0], m);
                var path = FPDFPageObj_CreateNewPath(p0.X, p0.Y);
                for (int i = 1; i < poly.Length; i++)
                {
                    var p = Vector2.Transform(poly[i], m);
                    FPDFPath_LineTo(path, p.X, p.Y);
                }
                FPDFPath_Close(path);
                FPDFPageObj_SetFillColor(path, c.R, c.G, c.B, (uint)MathF.Round(alpha * 255));
                FPDFPath_SetDrawMode(path, FillModeWinding, 0);
                FPDFPage_InsertObject(page, path);
            }
            FPDFPage_GenerateContent(page);
            return 0;
        });
        doc.InvalidatePageHandles(pageIndex);
    }
}
