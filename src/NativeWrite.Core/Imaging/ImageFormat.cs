namespace NativeWrite.Core.Imaging;

public static class ImageFormat
{
    public static string DetectMime(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47) return "image/png";
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return "image/jpeg";
        if (data.Length >= 12 && data[8] == 'W' && data[9] == 'E' && data[10] == 'B' && data[11] == 'P') return "image/webp";
        if (data.Length >= 2 && data[0] == 'B' && data[1] == 'M') return "image/bmp";
        return "application/octet-stream";
    }

    /// <summary>Reads JPEG dimensions from the SOF marker without decoding.</summary>
    public static bool TryReadJpegSize(ReadOnlySpan<byte> d, out int width, out int height, out int components)
    {
        width = height = components = 0;
        int i = 2;
        while (i + 9 < d.Length)
        {
            if (d[i] != 0xFF) { i++; continue; }
            byte marker = d[i + 1];
            int len = (d[i + 2] << 8) | d[i + 3];
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                height = (d[i + 5] << 8) | d[i + 6];
                width = (d[i + 7] << 8) | d[i + 8];
                components = d[i + 9];
                return width > 0 && height > 0;
            }
            i += 2 + len;
        }
        return false;
    }
}
