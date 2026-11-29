namespace NativeWrite.Core.Document;

/// <summary>The three document families NativeWrite opens.</summary>
public enum DocumentKind { Unknown = 0, Notebook = 1, Pdf = 2, Presentation = 3 }

/// <summary>File-type detection by content (magic bytes) with the extension as a tie-breaker.</summary>
public static class DocumentTypes
{
    public static readonly string[] NotebookExtensions = { ".nwnote" };
    public static readonly string[] PdfExtensions = { ".pdf" };
    public static readonly string[] PresentationExtensions = { ".pptx", ".ppt", ".ppsx", ".pps", ".potx", ".pot", ".pptm", ".ppsm", ".odp" };

    public static IEnumerable<string> AllExtensions => NotebookExtensions.Concat(PdfExtensions).Concat(PresentationExtensions);

    public static DocumentKind FromExtension(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (NotebookExtensions.Contains(ext)) return DocumentKind.Notebook;
        if (PdfExtensions.Contains(ext)) return DocumentKind.Pdf;
        if (PresentationExtensions.Contains(ext)) return DocumentKind.Presentation;
        return DocumentKind.Unknown;
    }

    /// <summary>Detects the kind from the first bytes of the file (reads at most 4 KB).</summary>
    public static DocumentKind Detect(string path)
    {
        var byExt = FromExtension(path);
        try
        {
            Span<byte> head = stackalloc byte[4096];
            int n;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.None))
                n = fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            return Detect(head[..n], byExt);
        }
        catch (IOException) { return byExt; }
        catch (UnauthorizedAccessException) { return byExt; }
    }

    public static DocumentKind Detect(ReadOnlySpan<byte> head, DocumentKind byExtension = DocumentKind.Unknown)
    {
        // PDF: "%PDF-" may be preceded by junk within the first 1 KB (allowed by readers).
        int pdf = head[..Math.Min(head.Length, 1024)].IndexOf("%PDF-"u8);
        if (pdf >= 0) return DocumentKind.Pdf;
        // SQLite with NativeWrite's application id ("NWRT" at offset 68).
        if (head.Length >= 72 && head.StartsWith("SQLite format 3\0"u8) && head.Slice(68, 4).SequenceEqual("NWRT"u8))
            return DocumentKind.Notebook;
        // OLE compound file: legacy .ppt/.pps/.pot (also .doc/.xls; trust the extension then).
        if (head.Length >= 8 && head.StartsWith(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }))
            return byExtension == DocumentKind.Presentation ? DocumentKind.Presentation : DocumentKind.Unknown;
        // ZIP: OOXML presentation or ODF presentation.
        if (head.Length >= 4 && head.StartsWith("PK\x03\x04"u8))
        {
            if (head.IndexOf("ppt/"u8) >= 0 || head.IndexOf("application/vnd.oasis.opendocument.presentation"u8) >= 0)
                return DocumentKind.Presentation;
            return byExtension == DocumentKind.Presentation ? DocumentKind.Presentation : DocumentKind.Unknown;
        }
        return byExtension == DocumentKind.Notebook ? DocumentKind.Notebook : DocumentKind.Unknown;
    }
}
