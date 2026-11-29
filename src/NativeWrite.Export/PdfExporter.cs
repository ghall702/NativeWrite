using System.Globalization;
using System.Numerics;
using System.Text;
using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Imaging;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Templates;

namespace NativeWrite.Export;

/// <summary>Decoded 8-bit RGBA pixels (row-major, stride = width*4).</summary>
public sealed record DecodedImage(int Width, int Height, byte[] Rgba);

/// <summary>Platform image decoder (Windows: Windows.Graphics.Imaging) for non-JPEG assets.</summary>
public interface IImageDecoder
{
    DecodedImage? Decode(byte[] data);
}

public sealed record PdfExportOptions
{
    public int? FirstPage { get; init; }
    public int? LastPage { get; init; }
    public bool IncludeTemplates { get; init; } = true;
    public bool IncludeBackground { get; init; } = true;
}

/// <summary>
/// Exports a note to PDF with exact physical page sizes (A4 = 595.28 × 841.89 pt), vector
/// handwriting (each stroke is its filled outline polygon, so pressure widths are preserved
/// at any zoom or print resolution), vector templates and embedded images.
/// </summary>
public sealed class PdfExporter(Func<string, (byte[] Data, string Mime)?> assets, IImageDecoder? decoder)
{
    public void Export(DocumentSnapshot doc, Stream output, PdfExportOptions? options = null)
    {
        options ??= new PdfExportOptions();
        var w = new PdfWriter(output);
        int catalog = w.Reserve(), pagesId = w.Reserve(), info = w.Reserve();
        int fontRegular = w.Reserve(), fontBold = w.Reserve();
        w.Object(fontRegular, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        w.Object(fontBold, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");

        var imageObjects = new Dictionary<string, int?>();
        var alphaStates = new Dictionary<int, int>(); // alpha*1000 → object id
        var pageIds = new List<int>();

        int first = Math.Clamp(options.FirstPage ?? 0, 0, Math.Max(0, doc.Pages.Count - 1));
        int last = Math.Clamp(options.LastPage ?? doc.Pages.Count - 1, first, doc.Pages.Count - 1);

        for (int pi = first; pi <= last; pi++)
        {
            var page = doc.Pages[pi];
            float wPt = page.Size.Width * Units.PtPerMm, hPt = page.Size.Height * Units.PtPerMm;
            var content = new ContentBuilder();
            var usedImages = new Dictionary<string, int>();
            var usedAlpha = new HashSet<int>();

            // Page coordinate system: millimetres, y down.
            content.Op($"{F(Units.PtPerMm)} 0 0 {F(-Units.PtPerMm)} 0 {F(hPt)} cm");

            var paper = page.Background ?? doc.Settings.Background;
            var template = TemplateRegistry.Get(page.TemplateId);
            if (options.IncludeBackground && paper.Value != ArgbColor.White.Value && !template.IsCover)
            {
                content.Fill(paper);
                content.Op($"0 0 {F(page.Size.Width)} {F(page.Size.Height)} re f");
            }
            if (options.IncludeTemplates)
                template.Render(new PdfTemplateCanvas(content, usedAlpha), page.Size, paper);

            foreach (var img in page.Images)
            {
                if (!imageObjects.TryGetValue(img.AssetId, out var objId))
                {
                    objId = WriteImage(w, img.AssetId);
                    imageObjects[img.AssetId] = objId;
                }
                if (objId is not int id) continue;
                string name = $"Im{id}";
                usedImages[name] = id;
                var b = img.Bounds; var c = img.Crop;
                float fw = b.Width / MathF.Max(1e-4f, c.Width), fh = b.Height / MathF.Max(1e-4f, c.Height);
                float fx = b.X - c.X * fw, fy = b.Y - c.Y * fh;
                content.Op("q");
                content.Op($"{F(b.X)} {F(b.Y)} {F(b.Width)} {F(b.Height)} re W n");
                content.Op($"{F(fw)} 0 0 {F(-fh)} {F(fx)} {F(fy + fh)} cm /{name} Do");
                content.Op("Q");
            }

            foreach (var s in page.Strokes)
            {
                var o = s.Outline;
                if (o.Polygon.Length < 3) continue;
                content.Op("q");
                float alpha = Math.Clamp(o.Opacity * (s.Style.Color.A / 255f), 0f, 1f);
                if (alpha < 0.999f)
                {
                    int key = (int)MathF.Round(alpha * 1000);
                    usedAlpha.Add(key);
                    content.Op($"/GA{key} gs");
                }
                content.Fill(s.Style.Color);
                content.Polygon(o.Polygon);
                content.Op("f"); // non-zero winding: self-overlaps are painted once
                content.Op("Q");
            }

            int contentId = w.Reserve();
            w.Stream(contentId, "", Encoding.ASCII.GetBytes(content.ToString()), compress: true);

            foreach (var key in usedAlpha)
                if (!alphaStates.ContainsKey(key))
                {
                    int gs = w.Reserve();
                    w.Object(gs, $"<< /Type /ExtGState /ca {F(key / 1000f)} /CA {F(key / 1000f)} >>");
                    alphaStates[key] = gs;
                }

            var res = new StringBuilder($"<< /Font << /F1 {fontRegular} 0 R /F2 {fontBold} 0 R >>");
            if (usedAlpha.Count > 0)
                res.Append(" /ExtGState << ").AppendJoin(' ', usedAlpha.Select(k => $"/GA{k} {alphaStates[k]} 0 R")).Append(" >>");
            if (usedImages.Count > 0)
                res.Append(" /XObject << ").AppendJoin(' ', usedImages.Select(kv => $"/{kv.Key} {kv.Value} 0 R")).Append(" >>");
            res.Append(" >>");

            int pageId = w.Reserve();
            w.Object(pageId, $"<< /Type /Page /Parent {pagesId} 0 R /MediaBox [0 0 {F(wPt)} {F(hPt)}] /Resources {res} /Contents {contentId} 0 R >>");
            pageIds.Add(pageId);
        }

        w.Object(pagesId, $"<< /Type /Pages /Count {pageIds.Count} /Kids [{string.Join(' ', pageIds.Select(i => $"{i} 0 R"))}] >>");
        w.Object(catalog, $"<< /Type /Catalog /Pages {pagesId} 0 R >>");
        w.Object(info, $"<< /Title {PdfWriter.TextString(doc.Title)} /Creator (NativeWrite) /Producer (NativeWrite PDF export) " +
                       $"/CreationDate {PdfWriter.Date(doc.CreatedUtc)} /ModDate {PdfWriter.Date(doc.ModifiedUtc)} >>");
        w.Finish(catalog, info);
    }

    private int? WriteImage(PdfWriter w, string assetId)
    {
        var a = assets(assetId);
        if (a is null) return null;
        var data = a.Value.Data;
        if (ImageFormat.DetectMime(data) == "image/jpeg" && ImageFormat.TryReadJpegSize(data, out int jw, out int jh, out int comps))
        {
            // JPEG passes straight through: no re-encoding, no quality loss.
            int id = w.Reserve();
            string cs = comps switch { 1 => "/DeviceGray", 4 => "/DeviceCMYK", _ => "/DeviceRGB" };
            string decode = comps == 4 ? " /Decode [1 0 1 0 1 0 1 0]" : "";
            w.Stream(id, $"/Type /XObject /Subtype /Image /Width {jw} /Height {jh} /ColorSpace {cs} /BitsPerComponent 8{decode} /Filter /DCTDecode", data, compress: false);
            return id;
        }
        var img = decoder?.Decode(data);
        if (img is null) return null;
        int n = img.Width * img.Height;
        var rgb = new byte[n * 3];
        byte[]? alpha = null;
        for (int i = 0; i < n; i++)
        {
            rgb[i * 3] = img.Rgba[i * 4]; rgb[i * 3 + 1] = img.Rgba[i * 4 + 1]; rgb[i * 3 + 2] = img.Rgba[i * 4 + 2];
            byte al = img.Rgba[i * 4 + 3];
            if (al != 255) { alpha ??= Enumerable.Repeat((byte)255, n).ToArray(); }
            if (alpha is not null) alpha[i] = al;
        }
        string smask = "";
        if (alpha is not null)
        {
            int sm = w.Reserve();
            w.Stream(sm, $"/Type /XObject /Subtype /Image /Width {img.Width} /Height {img.Height} /ColorSpace /DeviceGray /BitsPerComponent 8", alpha, compress: true);
            smask = $" /SMask {sm} 0 R";
        }
        int imgId = w.Reserve();
        w.Stream(imgId, $"/Type /XObject /Subtype /Image /Width {img.Width} /Height {img.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8{smask}", rgb, compress: true);
        return imgId;
    }

    internal static string F(float v) => MathF.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);
}

internal sealed class ContentBuilder
{
    private readonly StringBuilder _sb = new(4096);
    public void Op(string s) => _sb.Append(s).Append('\n');
    public void Fill(ArgbColor c) => Op($"{PdfExporter.F(c.R / 255f)} {PdfExporter.F(c.G / 255f)} {PdfExporter.F(c.B / 255f)} rg");
    public void StrokeColor(ArgbColor c) => Op($"{PdfExporter.F(c.R / 255f)} {PdfExporter.F(c.G / 255f)} {PdfExporter.F(c.B / 255f)} RG");
    public void Polygon(Vector2[] pts)
    {
        // Hot path: fixed-point (0.01 mm) formatting without culture/allocation overhead.
        Num(pts[0].X); _sb.Append(' '); Num(pts[0].Y); _sb.Append(" m\n");
        for (int i = 1; i < pts.Length; i++) { Num(pts[i].X); _sb.Append(' '); Num(pts[i].Y); _sb.Append(" l\n"); }
        _sb.Append("h\n");
    }

    private void Num(float v)
    {
        int q = (int)MathF.Round(v * 100);
        if (q < 0) { _sb.Append('-'); q = -q; }
        _sb.Append(q / 100);
        int frac = q % 100;
        if (frac != 0)
        {
            _sb.Append('.');
            if (frac < 10) _sb.Append('0').Append(frac);
            else if (frac % 10 == 0) _sb.Append(frac / 10);
            else _sb.Append(frac);
        }
    }
    public override string ToString() => _sb.ToString();
}

/// <summary>Renders templates into a PDF content stream (coordinates already in mm, y down).</summary>
internal sealed class PdfTemplateCanvas(ContentBuilder c, HashSet<int> usedAlpha) : ITemplateCanvas
{
    private void Alpha(ArgbColor color)
    {
        if (color.A == 255) return;
        int key = (int)MathF.Round(color.A / 255f * 1000);
        usedAlpha.Add(key);
        c.Op($"/GA{key} gs");
    }

    public void FillRect(RectF r, ArgbColor color)
    {
        c.Op("q"); Alpha(color); c.Fill(color);
        c.Op($"{PdfExporter.F(r.X)} {PdfExporter.F(r.Y)} {PdfExporter.F(r.Width)} {PdfExporter.F(r.Height)} re f");
        c.Op("Q");
    }

    public void StrokeRect(RectF r, float widthMm, ArgbColor color)
    {
        c.Op("q"); Alpha(color); c.StrokeColor(color);
        c.Op($"{PdfExporter.F(widthMm)} w {PdfExporter.F(r.X)} {PdfExporter.F(r.Y)} {PdfExporter.F(r.Width)} {PdfExporter.F(r.Height)} re S");
        c.Op("Q");
    }

    public void Line(Vector2 a, Vector2 b, float widthMm, ArgbColor color, bool dashed = false)
    {
        c.Op("q"); Alpha(color); c.StrokeColor(color);
        if (dashed) c.Op("[1.2 1.2] 0 d");
        c.Op($"{PdfExporter.F(widthMm)} w {PdfExporter.F(a.X)} {PdfExporter.F(a.Y)} m {PdfExporter.F(b.X)} {PdfExporter.F(b.Y)} l S");
        c.Op("Q");
    }

    public void Dot(Vector2 p, float radiusMm, ArgbColor color)
    {
        // Zero-length line with round caps renders as a filled circle.
        c.Op("q"); Alpha(color); c.StrokeColor(color);
        c.Op($"1 J {PdfExporter.F(radiusMm * 2)} w {PdfExporter.F(p.X)} {PdfExporter.F(p.Y)} m {PdfExporter.F(p.X)} {PdfExporter.F(p.Y)} l S");
        c.Op("Q");
    }

    public void Text(string text, Vector2 origin, float sizeMm, ArgbColor color, bool bold = false)
    {
        c.Op("q"); Alpha(color); c.Fill(color);
        // Flip back to y-up for glyphs.
        c.Op($"BT /{(bold ? "F2" : "F1")} {PdfExporter.F(sizeMm)} Tf 1 0 0 -1 {PdfExporter.F(origin.X)} {PdfExporter.F(origin.Y)} Tm {PdfWriter.Literal(text)} Tj ET");
        c.Op("Q");
    }
}
