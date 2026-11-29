using System.Numerics;
using Microsoft.Graphics.Canvas;
using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Templates;
using Windows.Foundation;

namespace NativeWrite.App.Rendering;

/// <summary>
/// Paints a page in page-millimetre coordinates: paper, template, images, ink. The caller sets
/// the transform. Shared by the screen cache, direct vector drawing, thumbnails and PNG export,
/// so all outputs look identical.
/// </summary>
internal static class PagePainter
{
    public static void Paint(CanvasDrawingSession ds, CanvasDevice device, Page page, PageSettings settings,
        ImageCache? images, float pixelsPerMm, RectF? visibleMm = null, ISet<Guid>? hiddenStrokes = null, ISet<Guid>? hiddenImages = null,
        IPageBackgroundProvider? backgrounds = null, bool inkOnly = false)
    {
        if (inkOnly) { }
        else if (page.ExternalBackground is not null && backgrounds is not null)
        {
            backgrounds.Draw(ds, device, page, pixelsPerMm, visibleMm);
        }
        else
        {
            var paper = page.BackgroundOverride ?? settings.Background;
            var template = TemplateRegistry.Get(page.TemplateId);
            ds.FillRectangle(0, 0, page.Size.Width, page.Size.Height, paper.ToColor());
            template.Render(new Win2DTemplateCanvas(ds, pixelsPerMm), page.Size, paper);
        }

        foreach (var img in page.Images)
        {
            if (hiddenImages?.Contains(img.Id) == true) continue;
            if (visibleMm is { } v && !v.Intersects(img.Bounds)) continue;
            DrawImage(ds, device, img, images);
        }

        foreach (var s in page.Strokes)
        {
            if (hiddenStrokes?.Contains(s.Id) == true) continue;
            if (visibleMm is { } v && !v.Intersects(s.Bounds)) continue;
            StrokeRenderer.Draw(ds, device, s);
        }
    }

    public static void DrawImage(CanvasDrawingSession ds, CanvasDevice device, ImageObject img, ImageCache? images)
    {
        var b = img.Bounds;
        var bmp = images?.Get(device, img.AssetId);
        if (bmp is null)
        {
            ds.FillRectangle(b.X, b.Y, b.Width, b.Height, Windows.UI.Color.FromArgb(255, 236, 238, 242));
            return;
        }
        var size = bmp.SizeInPixels;
        var c = img.Crop;
        var src = new Rect(c.X * size.Width, c.Y * size.Height, c.Width * size.Width, c.Height * size.Height);
        // Source rect is in DIPs of the bitmap; normalise for bitmaps with non-96 DPI metadata.
        double k = bmp.Dpi / 96.0;
        src = new Rect(src.X / k, src.Y / k, src.Width / k, src.Height / k);
        ds.DrawImage(bmp, new Rect(b.X, b.Y, b.Width, b.Height), src, 1f, CanvasImageInterpolation.HighQualityCubic);
    }

    /// <summary>Renders a page into a new bitmap of the requested pixel width.</summary>
    public static CanvasRenderTarget RenderToBitmap(CanvasDevice device, Page page, PageSettings settings, ImageCache? images, float pixelWidth)
    {
        float scale = pixelWidth / page.Size.Width;               // px per mm
        int w = Math.Max(1, (int)MathF.Round(page.Size.Width * scale));
        int h = Math.Max(1, (int)MathF.Round(page.Size.Height * scale));
        var rt = new CanvasRenderTarget(device, w, h, 96);
        using var ds = rt.CreateDrawingSession();
        ds.Antialiasing = CanvasAntialiasing.Antialiased;
        ds.Transform = Matrix3x2.CreateScale(scale);
        Paint(ds, device, page, settings, images, scale);
        return rt;
    }

    public static async Task<byte[]> RenderPngAsync(CanvasDevice device, Page page, PageSettings settings, ImageCache? images, float pixelWidth)
    {
        using var rt = RenderToBitmap(device, page, settings, images, pixelWidth);
        using var ms = new MemoryStream();
        await rt.SaveAsync(ms.AsRandomAccessStream(), CanvasBitmapFileFormat.Png);
        return ms.ToArray();
    }
}
