using Microsoft.Graphics.Canvas;
using Microsoft.UI.Dispatching;

namespace NativeWrite.App.Rendering;

/// <summary>
/// Decodes embedded images on background threads and caches GPU bitmaps. Pages draw a
/// placeholder until their image arrives, then get invalidated.
/// </summary>
internal sealed class ImageCache : IDisposable
{
    private readonly Dictionary<string, CanvasBitmap?> _bitmaps = new();
    private readonly HashSet<string> _loading = new();
    private readonly Func<string, byte[]?> _source;
    private readonly DispatcherQueue _ui;
    private CanvasDevice? _device;

    public ImageCache(Func<string, byte[]?> source, DispatcherQueue ui)
    {
        _source = source;
        _ui = ui;
    }

    public event Action<string>? Loaded;

    public CanvasBitmap? Get(CanvasDevice device, string assetId)
    {
        if (_device != device) { Clear(); _device = device; }
        if (_bitmaps.TryGetValue(assetId, out var b)) return b;
        if (_loading.Add(assetId)) _ = LoadAsync(device, assetId);
        return null;
    }

    private async Task LoadAsync(CanvasDevice device, string assetId)
    {
        CanvasBitmap? bmp = null;
        try
        {
            var bytes = await Task.Run(() => _source(assetId)).ConfigureAwait(false);
            if (bytes is not null)
            {
                using var ms = new MemoryStream(bytes);
                bmp = await CanvasBitmap.LoadAsync(device, ms.AsRandomAccessStream());
            }
        }
        catch (Exception ex) { Services.Log.Error($"Image {assetId} failed to decode", ex); }
        _ui.TryEnqueue(() =>
        {
            _loading.Remove(assetId);
            if (_device != device) { bmp?.Dispose(); return; }
            _bitmaps[assetId] = bmp;
            Loaded?.Invoke(assetId);
        });
    }

    /// <summary>Adds an already decoded bitmap (e.g. a fresh screenshot) to avoid a reload.</summary>
    public void Put(string assetId, CanvasBitmap bitmap)
    {
        _device ??= bitmap.Device;
        _bitmaps[assetId] = bitmap;
    }

    public void Clear()
    {
        foreach (var b in _bitmaps.Values) b?.Dispose();
        _bitmaps.Clear();
        _loading.Clear();
    }

    public void Dispose() => Clear();
}
