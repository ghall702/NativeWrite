using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Dispatching;
using NativeWrite.App.Rendering;
using NativeWrite.Core.Diagnostics;
using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;
using NativeWrite.Pdf;
using NativeWrite.Pdf.Documents;
using NativeWrite.Pdf.Rendering;
using Windows.Foundation;
using Windows.Graphics.DirectX;

namespace NativeWrite.App.Pdf;

/// <summary>
/// PDF pages as page backgrounds. Never blocks the UI: draws the best bitmap already cached
/// (a scaled preview while scrolling/zooming), asks PDFStudio's render scheduler for the exact
/// resolution (visible first, stale requests cancelled), and refreshes the page when it lands.
/// Beyond 4096 px only the visible region is rendered (tiles), so deep zoom stays sharp and cheap.
/// </summary>
public sealed class PdfPageBackgrounds : IPageBackgroundProvider, IDisposable
{
    private const int MaxWholePage = 4096;
    private readonly PdfSession _session;
    private readonly DispatcherQueue _ui;
    private readonly RenderScheduler _scheduler = RenderScheduler.Shared;
    // Whole-page bitmaps (also the blurry stand-ins while zooming) and deep-zoom tiles are kept
    // apart: large tiles used to evict every whole-page bitmap, leaving nothing to show (white).
    private readonly BitmapCache<CanvasBitmap> _cache = new(() => MemoryBudget.PageCacheBytes);
    private readonly BitmapCache<CanvasBitmap> _tiles = new(() => Math.Max(64L << 20, MemoryBudget.PageCacheBytes / 3));
    private readonly HashSet<RenderKey> _requested = new();
    private readonly HashSet<long> _inkRequested = new();
    private readonly object _owner = new();
    private bool _disposed;

    public PdfPageBackgrounds(PdfSession session, DispatcherQueue ui)
    {
        _session = session;
        _ui = ui;
        _cache.OnRemoved = b => b.Dispose();
        _tiles.OnRemoved = b => b.Dispose();
    }

    public event Action<Page?>? Updated;

    /// <summary>First time a page was drawn with its real pixels (for first-page timing).</summary>
    public event Action<int>? FirstPixels;
    private bool _firstPixelsRaised;

    public bool IsLive(Page page) => false;

    private int IndexOf(Page page)
    {
        var key = page.ExternalBackground;
        if (key is null || !key.StartsWith("pdf:", StringComparison.Ordinal) || !long.TryParse(key.AsSpan(4), out long pageKey)) return -1;
        return _session.Document.IndexOf(pageKey);
    }

    public void Draw(CanvasDrawingSession ds, CanvasDevice device, Page page, float pixelsPerMm, RectF? visibleMm)
    {
        var size = page.Size;
        ds.FillRectangle(0, 0, size.Width, size.Height, Microsoft.UI.Colors.White);
        int index = IndexOf(page);
        if (index < 0 || _disposed) return;
        EnsureStoredInk(index, page);

        var info = _session.Document.GetPage(index);
        int fullW = Math.Max(1, (int)MathF.Round(size.Width * pixelsPerMm));
        int fullH = Math.Max(1, (int)MathF.Round(size.Height * pixelsPerMm));
        long docId = _session.Document.Id;

        // 1. Whole-page bitmap (exact, or the closest cached as a stand-in).
        bool wholeFits = fullW <= MaxWholePage && fullH <= MaxWholePage;
        var whole = new RenderKey(docId, info.Key, info.Version, fullW, fullH, 0, 0, fullW, fullH, RenderOptions.Display.Flags);
        if (wholeFits && _cache.TryGet(whole, out var bmp))
        {
            ds.DrawImage(bmp, new Rect(0, 0, size.Width, size.Height));
            RaiseFirstPixels(index);
            return;
        }
        bool hasPreview = _cache.TryGetAny(docId, info.Key, k => Math.Abs(k.FullWidth - fullW) + (k.Version == info.Version ? 0 : 1_000_000), out _, out var preview);
        if (hasPreview)
            ds.DrawImage(preview, new Rect(0, 0, size.Width, size.Height), preview.Bounds, 1f, CanvasImageInterpolation.Linear);

        if (wholeFits)
        {
            // Only the current size is worth rendering: drop this page's renders for zoom levels
            // passed during the pinch, so the one that matters isn't stuck behind them.
            CancelStale(info.Key, whole, null);
            Request(whole, index, page, RenderPriority.Visible);
            return;
        }

        // 2. Deep zoom: render just the visible region at full resolution (plus a small margin),
        //    over a modest whole-page preview. Without any preview yet, the preview comes first
        //    (fast), so the page is never blank while the sharp tile renders.
        int pw = Math.Min(1600, MaxWholePage);
        int ph = (int)MathF.Round(pw * size.Height / size.Width);
        var previewKey = new RenderKey(docId, info.Key, info.Version, pw, ph, 0, 0, pw, ph, RenderOptions.Display.Flags);
        Request(previewKey, index, page, hasPreview ? RenderPriority.Prefetch : RenderPriority.Visible);
        if (visibleMm is not { } v) return;
        var vis = RectF.FromLTRB(MathF.Max(0, v.Left), MathF.Max(0, v.Top), MathF.Min(size.Width, v.Right), MathF.Min(size.Height, v.Bottom));
        if (vis.IsEmpty) return;
        // Snap the tile to a 256 px grid so small pans reuse it.
        const int Grid = 256;
        int x0 = (int)(vis.Left * pixelsPerMm) / Grid * Grid, y0 = (int)(vis.Top * pixelsPerMm) / Grid * Grid;
        int x1 = Math.Min(fullW, ((int)(vis.Right * pixelsPerMm) / Grid + 1) * Grid), y1 = Math.Min(fullH, ((int)(vis.Bottom * pixelsPerMm) / Grid + 1) * Grid);
        var tile = new RenderKey(docId, info.Key, info.Version, fullW, fullH, x0, y0, x1 - x0, y1 - y0, RenderOptions.Display.Flags);
        CancelStale(info.Key, tile, previewKey);
        if (_tiles.TryGet(tile, out var tb) || _cache.TryGet(tile, out tb)) // a tile covering the whole page lives in _cache
            ds.DrawImage(tb, new Rect(x0 / pixelsPerMm, y0 / pixelsPerMm, (x1 - x0) / pixelsPerMm, (y1 - y0) / pixelsPerMm));
        else Request(tile, index, page, RenderPriority.Visible);
    }

    /// <summary>
    /// Cancels this page's queued/running on-screen renders other than <paramref name="keep"/>
    /// (and <paramref name="keepToo"/>), and forgets them so they can be asked for again later.
    /// Cancelled queued requests never call back, so without forgetting them here a zoom level
    /// you came back to was treated as "already requested" forever — and stayed white.
    /// </summary>
    private void CancelStale(long pageKey, RenderKey keep, RenderKey? keepToo)
    {
        List<RenderKey>? dropped = null;
        _scheduler.CancelStale(_owner, r =>
        {
            if (r.Key.PageKey != pageKey || r.Priority != RenderPriority.Visible || r.Key.Equals(keep) || (keepToo is { } k2 && r.Key.Equals(k2))) return true;
            (dropped ??= new()).Add(r.Key);
            return false;
        });
        if (dropped is not null) lock (_requested) foreach (var k in dropped) _requested.Remove(k);
    }

    private void RaiseFirstPixels(int index)
    {
        if (_firstPixelsRaised) return;
        _firstPixelsRaised = true;
        FirstPixels?.Invoke(index);
    }

    /// <summary>Warms pages next to the viewport (called when the current page changes).</summary>
    public void Prefetch(Page page, float pixelsPerMm)
    {
        int index = IndexOf(page);
        if (index < 0) return;
        var info = _session.Document.GetPage(index);
        int w = Math.Min(MaxWholePage, (int)MathF.Round(page.Size.Width * pixelsPerMm));
        int h = Math.Min(MaxWholePage, (int)MathF.Round(page.Size.Height * pixelsPerMm));
        Request(new RenderKey(_session.Document.Id, info.Key, info.Version, w, h, 0, 0, w, h, RenderOptions.Display.Flags), index, page, RenderPriority.Prefetch);
    }

    private void Request(RenderKey key, int index, Page page, RenderPriority priority)
    {
        lock (_requested) if (!_requested.Add(key)) return;
        _scheduler.Enqueue(new RenderRequest
        {
            Key = key,
            Document = _session.Document,
            Priority = priority,
            Order = index,
            Owner = _owner,
            Options = RenderOptions.Display,
            Completed = (req, buffer) => OnRendered(req, buffer, page),
        });
    }

    /// <summary>Runs on the render thread: upload to the GPU there, then refresh the page on the UI thread.</summary>
    private void OnRendered(RenderRequest req, PixelBuffer? buffer, Page page)
    {
        lock (_requested) _requested.Remove(req.Key);
        if (buffer is null || _disposed) { buffer?.Dispose(); return; }
        try
        {
            using (buffer)
            {
                var device = CanvasDevice.GetSharedDevice();
                int w = buffer.Width, h = buffer.Height;
                byte[] bytes;
                if (buffer.Stride == w * 4) bytes = buffer.Span.ToArray();
                else
                {
                    bytes = new byte[w * h * 4];
                    for (int y = 0; y < h; y++) buffer.Span.Slice(y * buffer.Stride, w * 4).CopyTo(bytes.AsSpan(y * w * 4));
                }
                var bmp = CanvasBitmap.CreateFromBytes(device, bytes, w, h, DirectXPixelFormat.B8G8R8A8UIntNormalized, 96);
                (req.Key.IsWholePage ? _cache : _tiles).Add(req.Key, bmp, req.Key.ByteCost);
            }
        }
        catch (Exception ex) when (ex is COMException or ArgumentException)
        {
            Services.Log.Error("PDF page upload failed", ex);
            return;
        }
        _ui.TryEnqueue(() => { if (!_disposed) Updated?.Invoke(page); });
    }

    /// <summary>Moves NativeWrite ink saved in this page of the PDF into the editable layer (once).</summary>
    private void EnsureStoredInk(int index, Page page)
    {
        lock (_inkRequested) if (!_inkRequested.Add(page.Id.GetHashCode())) return;
        _ = Task.Run(() =>
        {
            try
            {
                var strokes = _session.TakeStoredInk(index);
                if (strokes is { Count: > 0 })
                    _ui.TryEnqueue(() => _session.AdoptStoredInk(page, strokes)); // also releases the save hold
            }
            catch (Exception ex) { Services.Log.Error("Reading saved ink failed", ex); }
        });
    }

    /// <summary>The PDF page changed (markup, rotation): redraw it (render keys include the page version).</summary>
    public void Refresh(Page page) => Updated?.Invoke(page);

    public void CancelPending()
    {
        // Requests for pages that scrolled away are cheap to redo; drop them so new pages render first.
        lock (_requested) _requested.Clear();
    }

    public void Dispose()
    {
        _disposed = true;
        _scheduler.CancelAll(_owner);
        _cache.Clear();
        _tiles.Clear();
    }
}
