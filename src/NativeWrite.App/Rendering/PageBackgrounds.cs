using Microsoft.Graphics.Canvas;
using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;

namespace NativeWrite.App.Rendering;

/// <summary>
/// Draws backgrounds for pages whose content comes from another engine (PDF pages, slides).
/// Implementations must never block: draw the best bitmap already available (or a placeholder),
/// request a better one in the background, and raise <see cref="Updated"/> when it arrives.
/// </summary>
public interface IPageBackgroundProvider
{
    /// <summary>Draws the background of <paramref name="page"/> in page millimetres (transform already set).</summary>
    void Draw(CanvasDrawingSession ds, CanvasDevice device, Page page, float pixelsPerMm, RectF? visibleMm);

    /// <summary>True when the background changes every frame (a playing slide show): no raster caching.</summary>
    bool IsLive(Page page);

    /// <summary>Raised (on the UI thread) when a page's background improved; null = all pages.</summary>
    event Action<Page?>? Updated;
}
