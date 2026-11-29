using System.Buffers.Binary;
using System.Text;
using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;

namespace NativeWrite.Core.Serialization;

/// <summary>
/// Compact binary encoding of page content.
///   "NWPC" | u16 version | sections*
///   section = u8 type | varint length | payload   (unknown types are skipped → forward compatible)
/// Points are quantised to 0.01 mm and delta/zig-zag/varint encoded; pressure is 16-bit,
/// tilt 2×i8, timestamps delta varint. Typical handwriting costs ~3–5 bytes per sample.
/// </summary>
public static class PageCodec
{
    public const ushort Version = 1;
    private const byte SectionStrokes = 1, SectionImages = 2;
    private const float Quantum = 100f; // units per mm

    public static byte[] Encode(IReadOnlyCollection<Stroke> strokes, IReadOnlyCollection<ImageObject> images)
    {
        var w = new ByteWriter(256 + strokes.Count * 64);
        w.Bytes("NWPC"u8);
        w.U16(Version);

        var s = new ByteWriter(strokes.Count * 128 + 16);
        s.VarU((uint)strokes.Count);
        foreach (var st in strokes) WriteStroke(s, st);
        w.U8(SectionStrokes); w.VarU((uint)s.Length); w.Bytes(s.Span);

        var im = new ByteWriter(images.Count * 64 + 8);
        im.VarU((uint)images.Count);
        foreach (var i in images)
        {
            im.Guid(i.Id); im.Str(i.AssetId);
            im.F32(i.Bounds.X); im.F32(i.Bounds.Y); im.F32(i.Bounds.Width); im.F32(i.Bounds.Height);
            im.F32(i.Crop.X); im.F32(i.Crop.Y); im.F32(i.Crop.Width); im.F32(i.Crop.Height);
            im.U8(i.Locked ? (byte)1 : (byte)0);
            im.VarU((uint)i.PixelWidth); im.VarU((uint)i.PixelHeight);
        }
        w.U8(SectionImages); w.VarU((uint)im.Length); w.Bytes(im.Span);
        return w.ToArray();
    }

    public static (List<Stroke> Strokes, List<ImageObject> Images) Decode(ReadOnlySpan<byte> data)
    {
        var strokes = new List<Stroke>();
        var images = new List<ImageObject>();
        if (data.Length == 0) return (strokes, images);
        var r = new ByteReader(data);
        if (!r.Take(4).SequenceEqual("NWPC"u8)) throw new InvalidDataException("Not a NativeWrite page.");
        ushort version = r.U16();
        if (version > Version + 100) throw new InvalidDataException($"Page format {version} is too new.");
        while (!r.End)
        {
            byte type = r.U8();
            int len = (int)r.VarU();
            var payload = r.Take(len);
            var pr = new ByteReader(payload);
            switch (type)
            {
                case SectionStrokes:
                {
                    uint n = pr.VarU();
                    for (int i = 0; i < n; i++) strokes.Add(ReadStroke(ref pr));
                    break;
                }
                case SectionImages:
                {
                    uint n = pr.VarU();
                    for (int i = 0; i < n; i++)
                    {
                        var id = pr.Guid(); var asset = pr.Str();
                        var b = new RectF(pr.F32(), pr.F32(), pr.F32(), pr.F32());
                        var c = new RectF(pr.F32(), pr.F32(), pr.F32(), pr.F32());
                        bool locked = pr.U8() != 0;
                        int pw = (int)pr.VarU(), ph = (int)pr.VarU();
                        images.Add(new ImageObject { Id = id, AssetId = asset, Bounds = b, Crop = c, Locked = locked, PixelWidth = pw, PixelHeight = ph });
                    }
                    break;
                }
                default: break; // unknown future section: skipped
            }
        }
        return (strokes, images);
    }

    private static void WriteStroke(ByteWriter w, Stroke s)
    {
        var pts = s.Points;
        bool hasTilt = false, hasTime = false;
        foreach (var p in pts) { if (p.TiltX != 0 || p.TiltY != 0) hasTilt = true; if (p.TimeMs != 0) hasTime = true; }
        w.Guid(s.Id);
        w.U8((byte)s.Style.Tool);
        w.U32(s.Style.Color.Value);
        w.F32(s.Style.WidthMm);
        w.F32(s.Style.Opacity);
        byte flags = (byte)((s.HasPressure ? 1 : 0) | (hasTilt ? 2 : 0) | (hasTime ? 4 : 0));
        w.U8(flags);
        w.VarU((uint)pts.Length);
        int px = 0, py = 0; uint pt = 0;
        foreach (var p in pts)
        {
            int qx = (int)MathF.Round(p.X * Quantum), qy = (int)MathF.Round(p.Y * Quantum);
            w.VarS(qx - px); w.VarS(qy - py);
            px = qx; py = qy;
            if (s.HasPressure) w.U16((ushort)Math.Clamp(p.Pressure * 65535f, 0, 65535));
            if (hasTilt) { w.U8((byte)p.TiltX); w.U8((byte)p.TiltY); }
            if (hasTime) { w.VarU(p.TimeMs - pt); pt = p.TimeMs; }
        }
    }

    private static Stroke ReadStroke(ref ByteReader r)
    {
        var id = r.Guid();
        var tool = (ToolKind)r.U8();
        var color = new ArgbColor(r.U32());
        float width = r.F32(), opacity = r.F32();
        byte flags = r.U8();
        bool hasPressure = (flags & 1) != 0, hasTilt = (flags & 2) != 0, hasTime = (flags & 4) != 0;
        int n = (int)r.VarU();
        var pts = new InkPoint[Math.Max(1, n)];
        int px = 0, py = 0; uint pt = 0;
        for (int i = 0; i < n; i++)
        {
            px += r.VarS(); py += r.VarS();
            float pr = hasPressure ? r.U16() / 65535f : InkPoint.NominalPressure;
            sbyte tx = 0, ty = 0;
            if (hasTilt) { tx = (sbyte)r.U8(); ty = (sbyte)r.U8(); }
            if (hasTime) pt += r.VarU();
            pts[i] = new InkPoint(px / Quantum, py / Quantum, pr, tx, ty, pt);
        }
        return new Stroke(id, new StrokeStyle(tool, color, width, opacity), pts, hasPressure);
    }
}

internal sealed class ByteWriter(int capacity)
{
    private byte[] _buf = new byte[Math.Max(16, capacity)];
    private int _len;
    public int Length => _len;
    public ReadOnlySpan<byte> Span => _buf.AsSpan(0, _len);
    public byte[] ToArray() => _buf.AsSpan(0, _len).ToArray();

    private Span<byte> Grow(int n)
    {
        if (_len + n > _buf.Length) Array.Resize(ref _buf, Math.Max(_buf.Length * 2, _len + n));
        var s = _buf.AsSpan(_len, n); _len += n; return s;
    }
    public void U8(byte v) => Grow(1)[0] = v;
    public void U16(ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(Grow(2), v);
    public void U32(uint v) => BinaryPrimitives.WriteUInt32LittleEndian(Grow(4), v);
    public void F32(float v) => BinaryPrimitives.WriteSingleLittleEndian(Grow(4), v);
    public void Bytes(ReadOnlySpan<byte> b) => b.CopyTo(Grow(b.Length));
    public void Guid(Guid g) => g.TryWriteBytes(Grow(16));
    public void VarU(uint v) { while (v >= 0x80) { U8((byte)(v | 0x80)); v >>= 7; } U8((byte)v); }
    public void VarS(int v) => VarU((uint)((v << 1) ^ (v >> 31)));
    public void Str(string s) { var b = Encoding.UTF8.GetBytes(s); VarU((uint)b.Length); Bytes(b); }
}

internal ref struct ByteReader(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _d = data;
    private int _p;
    public readonly bool End => _p >= _d.Length;
    public ReadOnlySpan<byte> Take(int n)
    {
        if (_p + n > _d.Length) throw new InvalidDataException("Truncated page data.");
        var s = _d.Slice(_p, n); _p += n; return s;
    }
    public byte U8() => Take(1)[0];
    public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public float F32() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));
    public Guid Guid() => new(Take(16));
    public uint VarU()
    {
        uint v = 0; int shift = 0;
        while (true)
        {
            byte b = U8();
            v |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return v;
            shift += 7;
            if (shift > 28) throw new InvalidDataException("Bad varint.");
        }
    }
    public int VarS() { uint u = VarU(); return (int)(u >> 1) ^ -(int)(u & 1); }
    public string Str() { int n = (int)VarU(); return Encoding.UTF8.GetString(Take(n)); }
}
