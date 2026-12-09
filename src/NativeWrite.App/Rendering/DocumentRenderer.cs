using System.Diagnostics;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using NativeWrite.Core.Diagnostics;
using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Layout;
using Windows.Foundation;

namespace NativeWrite.App.Rendering;

/// <summary>
/// Draws the "dry" document: only pages intersecting the viewport, each from a GPU bitmap
/// cache rasterised at a quantised zoom level. While panning/zooming caches are reused
/// (scaled) and only re-rasterised once the gesture settles, keeping frames cheap.
/// Beyond the cache resolution limit, visible content is drawn directly as vectors.
/// </summary>
internal sealed class DocumentRenderer : IDisposable
{
    private sealed class PageCache : IDisposable
    {
        public CanvasRenderTarget? Target;
        public float PxPerMm;
        public long Revision = -1;
        public void Dispose() { Target?.Dispose(); Target = null; }
    }

    private const int MaxCacheDimension = 4096;
    private const int MaxRasterisationsPerFrame = 2;

    private readonly Dictionary<Guid, PageCache> _caches = new();
    private readonly ImageCache _images;

    public DocumentRenderer(ImageCache images) { _images = images; }

    public NoteDocument? Document { get; set; }
    /// <summary>Backgrounds for PDF pages and slides (null for notebooks).</summary>
    public IPageBackgroundProvider? Backgrounds { get; set; }
    /// <summary>Workspace colour behind the pages (black for slide shows).</summary>
    public Windows.UI.Color WorkspaceColor { get; set; } = Theme.Workspace;
    /// <summary>Draw page shadows (off for full-screen slide shows).</summary>
    public bool PageShadows { get; set; } = true;
    public PageLayout Layout { get; } = new();
    public Viewport Viewport { get; } = new();
    /// <summary>True while a gesture or kinetic scroll runs: reuse caches, don't re-rasterise.</summary>
    public bool Interacting { get; set; }
    /// <summary>Strokes/images temporarily drawn by the live layer (e.g. a selection being moved).</summary>
    public HashSet<Guid> HiddenStrokes { get; } = new();
    public HashSet<Guid> HiddenImages { get; } = new();
    public Guid? HiddenPage { get; set; }

    /// <summary>Set when more work remains (caller should invalidate again next frame).</summary>
    public bool NeedsAnotherFrame { get; private set; }

    public void RelayoutFromDocument()
    {
        if (Document is null) return;
        Layout.Update(Document.Pages.Select(p => p.Size).ToList(), Document.Settings.Scroll);
    }

    public void Draw(CanvasDrawingSession ds, CanvasDevice device, float rasterScale)
    {
        var sw = Stopwatch.StartNew();
        NeedsAnotherFrame = false;
        ds.Clear(WorkspaceColor);
        var doc = Document;
        if (doc is null || Layout.Count != doc.Pages.Count) return;

        var visible = Viewport.VisibleWorld;
        var (first, last) = Layout.VisibleRange(visible.Inflate(4));
        float screenPxPerMm = Viewport.Scale * rasterScale;
        int rasterised = 0;
        var keep = new HashSet<Guid>();

        for (int i = first; i <= last && i >= 0; i++)
        {
            var page = doc.Pages[i];
            var world = Layout.PageRects[i];
            var screen = Viewport.WorldToScreen(world);
            keep.Add(page.Id);
            if (PageShadows) DrawShadow(ds, screen);

            bool hidden = HiddenPage == page.Id && (HiddenStrokes.Count > 0 || HiddenImages.Count > 0);
            float bucket = Bucket(screenPxPerMm);
            float cap = MaxCacheDimension / MathF.Max(page.Size.Width, page.Size.Height);
            bool live = Backgrounds?.IsLive(page) == true;
            // PDF pages above the whole-page bitmap limit must be drawn per visible region (sharp tiles);
            // the 5 % slack is only for our own pages, which rasterise fine slightly past the cap.
            bool external = page.ExternalBackground is not null && Backgrounds is not null;
            bool vectorMode = bucket > cap * (external ? 1f : 1.05f) || hidden || live;

            if (vectorMode)
            {
                // Deep zoom (or a live edit on this page): draw only what is visible, as vectors.
                var visiblePage = RectF.FromLTRB(visible.Left - world.X, visible.Top - world.Y, visible.Right - world.X, visible.Bottom - world.Y);
                using (ds.CreateLayer(1f, new Rect(screen.X, screen.Y, screen.Width, screen.Height)))
                {
                    var old = ds.Transform;
                    ds.Transform = Matrix3x2.CreateTranslation(world.X, world.Y) * Viewport.WorldToScreenMatrix * old;
                    PagePainter.Paint(ds, device, page, doc.Settings, _images, screenPxPerMm, live ? null : visiblePage,
                        hidden ? HiddenStrokes : null, hidden ? HiddenImages : null, Backgrounds);
                    ds.Transform = old;
                }
                continue;
            }

            _caches.TryGetValue(page.Id, out var cache);
            bool stale = cache?.Target is null || cache.Revision != page.Revision;
            bool wrongScale = cache?.Target is not null && MathF.Abs(cache.PxPerMm - bucket) > bucket * 0.01f;
            bool mayRaster = rasterised < MaxRasterisationsPerFrame && (!Interacting || cache?.Target is null);
            if ((stale || wrongScale) && mayRaster)
            {
                cache ??= _caches[page.Id] = new PageCache();
                Rasterise(device, cache, page, doc.Settings, bucket);
                rasterised++;
            }
            else if (stale || wrongScale) NeedsAnotherFrame = !Interacting || cache?.Target is null;

            if (cache?.Target is { } target)
                ds.DrawImage(target, new Rect(screen.X, screen.Y, screen.Width, screen.Height), target.Bounds, 1f,
                    Interacting ? CanvasImageInterpolation.Linear : CanvasImageInterpolation.HighQualityCubic);
        }

        // Evict caches for pages far from the viewport.
        if (_caches.Count > keep.Count + 6)
        {
            foreach (var id in _caches.Keys.Where(k => !keep.Contains(k)).ToList())
            {
                _caches[id].Dispose();
                _caches.Remove(id);
            }
        }
        if (rasterised > 0) PerfStats.DryRenderMs.Add(sw.Elapsed.TotalMilliseconds);
    }

    private static float Bucket(float pxPerMm)
    {
        // Third-octave steps: at most ~26% upscaling between re-rasterisations.
        float b = MathF.Pow(2, MathF.Ceiling(MathF.Log2(MathF.Max(0.05f, pxPerMm)) * 3) / 3);
        return b;
    }

    private void Rasterise(CanvasDevice device, PageCache cache, Page page, PageSettings settings, float pxPerMm)
    {
        int w = Math.Max(1, (int)MathF.Ceiling(page.Size.Width * pxPerMm));
        int h = Math.Max(1, (int)MathF.Ceiling(page.Size.Height * pxPerMm));
        if (cache.Target is null || cache.Target.SizeInPixels.Width != w || cache.Target.SizeInPixels.Height != h)
        {
            cache.Target?.Dispose();
            cache.Target = new CanvasRenderTarget(device, w, h, 96);
        }
        using (var ds = cache.Target.CreateDrawingSession())
        {
            ds.Transform = Matrix3x2.CreateScale(pxPerMm);
            PagePainter.Paint(ds, device, page, settings, _images, pxPerMm, backgrounds: Backgrounds);
        }
        cache.PxPerMm = pxPerMm;
        cache.Revision = page.Revision;
    }

    /// <summary>
    /// Fast path after committing ink: draws the new strokes onto the existing cache instead
    /// of re-rasterising the whole page.
    /// </summary>
    public void AppendStrokes(CanvasDevice device, Page page, long previousRevision, IEnumerable<Stroke> strokes)
    {
        if (!_caches.TryGetValue(page.Id, out var cache) || cache.Target is null || cache.Revision != previousRevision) return;
        using (var ds = cache.Target.CreateDrawingSession())
        {
            ds.Transform = Matrix3x2.CreateScale(cache.PxPerMm);
            foreach (var s in strokes) StrokeRenderer.Draw(ds, device, s);
        }
        cache.Revision = page.Revision;
    }

    public void InvalidatePage(Guid pageId)
    {
        if (_caches.TryGetValue(pageId, out var c)) c.Revision = -1;
    }

    public void InvalidateAll()
    {
        foreach (var c in _caches.Values) c.Revision = -1;
    }

    private static void DrawShadow(CanvasDrawingSession ds, RectF r)
    {
        // Two soft layers read as a subtle paper shadow without a blur effect per frame.
        ds.FillRoundedRectangle(r.X - 1, r.Y, r.Width + 2, r.Height + 2.5f, 2, 2, Windows.UI.Color.FromArgb(18, 0, 0, 0));
        ds.FillRoundedRectangle(r.X - 0.5f, r.Y + 0.5f, r.Width + 1, r.Height + 1, 1, 1, Windows.UI.Color.FromArgb(26, 0, 0, 0));
    }

    public void Dispose()
    {
        foreach (var c in _caches.Values) c.Dispose();
        _caches.Clear();
    }
}
