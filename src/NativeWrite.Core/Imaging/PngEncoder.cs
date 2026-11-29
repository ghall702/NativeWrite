using System.Buffers.Binary;
using System.IO.Compression;

namespace NativeWrite.Core.Imaging;

/// <summary>
/// Minimal, dependency-free PNG encoder for 32-bit BGRA frame buffers (as produced by GDI /
/// DXGI screen capture). Uses the "Sub" filter, which compresses screen content well and is fast.
/// </summary>
public static class PngEncoder
{
    public static void EncodeBgra(Stream output, ReadOnlySpan<byte> bgra, int width, int height, int stride,
        bool includeAlpha = false, CompressionLevel level = CompressionLevel.Fastest)
    {
        if (width <= 0 || height <= 0) throw new ArgumentException("Empty image");
        int bpp = includeAlpha ? 4 : 3;
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..], height);
        ihdr[8] = 8; ihdr[9] = (byte)(includeAlpha ? 6 : 2); ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
        WriteChunk(output, "IHDR"u8, ihdr);

        using var idat = new MemoryStream(width * height + height);
        using (var z = new ZLibStream(idat, level, leaveOpen: true))
        {
            var row = new byte[1 + width * bpp];
            for (int y = 0; y < height; y++)
            {
                var src = bgra.Slice(y * stride, width * 4);
                row[0] = 1; // Sub filter
                int prevR = 0, prevG = 0, prevB = 0, prevA = 0;
                for (int x = 0, o = 1; x < width; x++)
                {
                    int b = src[x * 4], g = src[x * 4 + 1], r = src[x * 4 + 2], a = src[x * 4 + 3];
                    row[o++] = (byte)(r - prevR); row[o++] = (byte)(g - prevG); row[o++] = (byte)(b - prevB);
                    if (includeAlpha) { row[o++] = (byte)(a - prevA); prevA = a; }
                    prevR = r; prevG = g; prevB = b;
                }
                z.Write(row);
            }
        }
        WriteChunk(output, "IDAT"u8, idat.GetBuffer().AsSpan(0, (int)idat.Length));
        WriteChunk(output, "IEND"u8, ReadOnlySpan<byte>.Empty);
    }

    /// <summary>Reads width/height from a PNG header without decoding.</summary>
    public static bool TryReadSize(ReadOnlySpan<byte> png, out int width, out int height)
    {
        width = height = 0;
        if (png.Length < 24 || png[0] != 0x89 || png[1] != 0x50) return false;
        width = BinaryPrimitives.ReadInt32BigEndian(png[16..]);
        height = BinaryPrimitives.ReadInt32BigEndian(png[20..]);
        return width > 0 && height > 0;
    }

    private static void WriteChunk(Stream s, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        s.Write(type);
        s.Write(data);
        uint crc = Crc32.Update(Crc32.Update(0xFFFFFFFFu, type), data) ^ 0xFFFFFFFFu;
        BinaryPrimitives.WriteUInt32BigEndian(len, crc);
        s.Write(len);
    }
}

internal static class Crc32
{
    private static readonly uint[] Table = Build();
    private static uint[] Build()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }
    public static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }
}
