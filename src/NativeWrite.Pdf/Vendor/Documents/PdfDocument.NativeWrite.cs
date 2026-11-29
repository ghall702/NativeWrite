namespace NativeWrite.Pdf.Documents;

// NativeWrite does not edit PDF text, so PDFStudio's font embedding partial is not vendored.
public sealed partial class PdfDocument
{
    private void CloseFonts() { }
}
