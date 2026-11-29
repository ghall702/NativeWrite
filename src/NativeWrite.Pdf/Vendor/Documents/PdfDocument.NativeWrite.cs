namespace NativeWrite.Pdf.Documents;

// NativeWrite does not edit PDF text, so PDFStudio's font embedding partial is not vendored.
public sealed partial class PdfDocument
{
    private void CloseFonts() { }

    /// <summary>
    /// Set when NativeWrite moved its own ink annotations out of the in-memory document into the
    /// editable ink layer. Recycling (reopening from disk) would bring them back, so it is disabled.
    /// </summary>
    public bool PinnedInMemory { get; internal set; }
}
