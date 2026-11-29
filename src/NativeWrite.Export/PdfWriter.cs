using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace NativeWrite.Export;

/// <summary>Low-level PDF 1.7 object writer (no external dependencies).</summary>
internal sealed class PdfWriter
{
    private readonly Stream _out;
    private readonly List<long> _offsets = new() { 0 };
    private long _pos;

    public PdfWriter(Stream output)
    {
        _out = output;
        Raw("%PDF-1.7\n%âãÏÓ\n", latin1: true);
    }

    public int Reserve() { _offsets.Add(-1); return _offsets.Count - 1; }

    public void Object(int id, string body)
    {
        _offsets[id] = _pos;
        Raw($"{id} 0 obj\n{body}\nendobj\n");
    }

    public void Stream(int id, string dict, ReadOnlySpan<byte> data, bool compress)
    {
        byte[] payload;
        string filter = "";
        if (compress)
        {
            using var ms = new MemoryStream();
            using (var z = new ZLibStream(ms, data.Length > 1 << 20 ? CompressionLevel.Fastest : CompressionLevel.Optimal, leaveOpen: true)) z.Write(data);
            payload = ms.ToArray();
            filter = " /Filter /FlateDecode";
        }
        else payload = data.ToArray();
        _offsets[id] = _pos;
        Raw($"{id} 0 obj\n<< {dict}{filter} /Length {payload.Length} >>\nstream\n");
        Bytes(payload);
        Raw("\nendstream\nendobj\n");
    }

    public void Finish(int catalogId, int infoId)
    {
        long xref = _pos;
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"xref\n0 {_offsets.Count}\n0000000000 65535 f \n");
        for (int i = 1; i < _offsets.Count; i++) sb.Append(CultureInfo.InvariantCulture, $"{_offsets[i]:D10} 00000 n \n");
        sb.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {_offsets.Count} /Root {catalogId} 0 R /Info {infoId} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        Raw(sb.ToString());
        _out.Flush();
    }

    private void Raw(string s, bool latin1 = false) => Bytes(latin1 ? Encoding.Latin1.GetBytes(s) : Encoding.ASCII.GetBytes(s));

    private void Bytes(ReadOnlySpan<byte> b) { _out.Write(b); _pos += b.Length; }

    /// <summary>PDF text string literal with escaping (Latin-1 subset; other characters become '?').</summary>
    public static string Literal(string s)
    {
        var sb = new StringBuilder("(");
        foreach (char c in s)
        {
            if (c is '(' or ')' or '\\') sb.Append('\\').Append(c);
            else if (c < 32 || c > 255) sb.Append('?');
            else sb.Append(c);
        }
        return sb.Append(')').ToString();
    }

    /// <summary>UTF-16BE hex string for metadata (supports any title).</summary>
    public static string TextString(string s)
    {
        var sb = new StringBuilder("<FEFF");
        foreach (var b in Encoding.BigEndianUnicode.GetBytes(s)) sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
        return sb.Append('>').ToString();
    }

    public static string Date(DateTime utc) => $"(D:{utc.ToUniversalTime():yyyyMMddHHmmss}Z)";
}
