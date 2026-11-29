using System.Runtime.InteropServices.WindowsRuntime;
using NativeWrite.Export;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace NativeWrite.App.Services;

/// <summary>Windows Imaging Component decoder for PDF export (runs on background threads).</summary>
internal sealed class WicImageDecoder : IImageDecoder
{
    public DecodedImage? Decode(byte[] data)
    {
        try
        {
            return Task.Run(async () =>
            {
                using var ms = new MemoryStream(data);
                var decoder = await BitmapDecoder.CreateAsync(ms.AsRandomAccessStream());
                var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Rgba8, BitmapAlphaMode.Straight, new BitmapTransform(),
                    ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
                return new DecodedImage((int)decoder.OrientedPixelWidth, (int)decoder.OrientedPixelHeight, pixels.DetachPixelData());
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Log.Error("Image decode for export failed", ex);
            return null;
        }
    }
}

internal static class ImageProbe
{
    public static async Task<(int Width, int Height)> GetSizeAsync(byte[] data)
    {
        try
        {
            using var ms = new MemoryStream(data);
            var d = await BitmapDecoder.CreateAsync(ms.AsRandomAccessStream());
            return ((int)d.OrientedPixelWidth, (int)d.OrientedPixelHeight);
        }
        catch { return (0, 0); }
    }

    /// <summary>Re-encodes any WIC-readable image to PNG (keeps notes in widely supported formats).</summary>
    public static async Task<byte[]?> ToPngAsync(byte[] data)
    {
        try
        {
            using var src = new MemoryStream(data);
            var d = await BitmapDecoder.CreateAsync(src.AsRandomAccessStream());
            var sb = await d.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            var outStream = new InMemoryRandomAccessStream();
            var e = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, outStream);
            e.SetSoftwareBitmap(sb);
            await e.FlushAsync();
            var bytes = new byte[outStream.Size];
            await outStream.AsStreamForRead().ReadExactlyAsync(bytes);
            return bytes;
        }
        catch { return null; }
    }
}

internal static class ClipboardImages
{
    public static async Task<byte[]?> TryGetImageAsync()
    {
        try
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Bitmap)) return null;
            var reference = await content.GetBitmapAsync();
            using var stream = await reference.OpenReadAsync();
            var bytes = new byte[stream.Size];
            await stream.AsStreamForRead().ReadExactlyAsync(bytes);
            return await ImageProbe.ToPngAsync(bytes) ?? bytes;
        }
        catch (Exception ex) { Log.Error("Clipboard image paste failed", ex); return null; }
    }
}
