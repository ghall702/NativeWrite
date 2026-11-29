using System.Numerics;
using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;

namespace NativeWrite.Core.Layout;

/// <summary>
/// Computes where each page sits in "world" space (millimetres). Pure function of page sizes
/// and the scroll direction; the viewport never changes content geometry.
/// </summary>
public sealed class PageLayout
{
    public const float PageGap = 8f;       // mm between pages / spreads
    public const float SpreadGap = 1.5f;   // mm between facing pages in a two-page spread
    public const float Margin = 10f;       // mm of workspace around content

    private RectF[] _rects = Array.Empty<RectF>();

    public ScrollDirection Direction { get; private set; }
    public IReadOnlyList<RectF> PageRects => _rects;
    public RectF ContentBounds { get; private set; }
    public int Count => _rects.Length;

    public void Update(IReadOnlyList<SizeMm> sizes, ScrollDirection direction)
    {
        Direction = direction;
        var rects = new RectF[sizes.Count];
        if (sizes.Count == 0) { _rects = rects; ContentBounds = RectF.Empty; return; }

        switch (direction)
        {
            case ScrollDirection.Vertical:
            {
                float maxW = sizes.Max(s => s.Width), y = 0;
                for (int i = 0; i < sizes.Count; i++)
                {
                    rects[i] = new RectF((maxW - sizes[i].Width) / 2, y, sizes[i].Width, sizes[i].Height);
                    y += sizes[i].Height + PageGap;
                }
                break;
            }
            case ScrollDirection.Horizontal:
            {
                float maxH = sizes.Max(s => s.Height), x = 0;
                for (int i = 0; i < sizes.Count; i++)
                {
                    rects[i] = new RectF(x, (maxH - sizes[i].Height) / 2, sizes[i].Width, sizes[i].Height);
                    x += sizes[i].Width + PageGap;
                }
                break;
            }
            case ScrollDirection.TwoPageHorizontal:
            {
                float maxH = sizes.Max(s => s.Height), x = 0;
                for (int i = 0; i < sizes.Count; i += 2)
                {
                    rects[i] = new RectF(x, (maxH - sizes[i].Height) / 2, sizes[i].Width, sizes[i].Height);
                    x += sizes[i].Width;
                    if (i + 1 < sizes.Count)
                    {
                        x += SpreadGap;
                        rects[i + 1] = new RectF(x, (maxH - sizes[i + 1].Height) / 2, sizes[i + 1].Width, sizes[i + 1].Height);
                        x += sizes[i + 1].Width;
                    }
                    x += PageGap * 2;
                }
                break;
            }
        }
        _rects = rects;
        var b = rects[0];
        foreach (var r in rects) b = b.Union(r);
        ContentBounds = b;
    }

    private bool IsVertical => Direction == ScrollDirection.Vertical;

    /// <summary>Index of the page containing the world point, or -1.</summary>
    public int HitTest(Vector2 world)
    {
        int i = NearestIndex(world);
        return i >= 0 && _rects[i].Contains(world) ? i : -1;
    }

    /// <summary>Page nearest to the world point along the scroll axis (binary search).</summary>
    public int NearestIndex(Vector2 world)
    {
        if (_rects.Length == 0) return -1;
        float key = IsVertical ? world.Y : world.X;
        int lo = 0, hi = _rects.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            float end = IsVertical ? _rects[mid].Bottom : _rects[mid].Right;
            if (key > end + PageGap / 2) lo = mid + 1; else hi = mid;
        }
        // In two-page mode the pair partner may be the better match.
        if (Direction == ScrollDirection.TwoPageHorizontal && lo + 1 < _rects.Length && !_rects[lo].Contains(world) && _rects[lo + 1].Contains(world))
            return lo + 1;
        return lo;
    }

    /// <summary>Indices of pages intersecting the world rectangle (inclusive range, or empty).</summary>
    public (int First, int Last) VisibleRange(RectF world)
    {
        if (_rects.Length == 0) return (0, -1);
        int first = NearestIndex(world.TopLeft);
        if (first > 0 && Direction == ScrollDirection.TwoPageHorizontal) first--;
        int last = first;
        while (last + 1 < _rects.Length && (IsVertical ? _rects[last + 1].Top <= world.Bottom : _rects[last + 1].Left <= world.Right))
            last++;
        while (first <= last && !_rects[first].Intersects(world)) first++;
        if (first > last) return (0, -1);
        return (first, last);
    }
}
