// Adapted from PDFStudio (https://github.com/ghall702/PDFStudio) commit dddd4eb51ac293c0c1cad410391c69444afe0655, Documents/PdfDocument.Print.cs.
// Same owner as NativeWrite; reused with permission. See THIRD-PARTY-NOTICES.md.
using NativeWrite.Pdf.Pdfium;
using static NativeWrite.Pdf.Pdfium.Native;

namespace NativeWrite.Pdf.Documents;

public sealed partial class PdfDocument
{
    /// <summary>
    /// Renders a page into a Windows device context (printer DC) as vector output. <paramref name="rotate"/> is in
    /// quarter turns. Holds the gate at background priority so on-screen rendering keeps precedence.
    /// </summary>
    public void RenderToDeviceContext(int index, IntPtr hdc, int x, int y, int w, int h, int rotate, bool grayscale, bool annotations)
    {
        using var g = PdfiumGate.Enter(GatePriority.Background);
        var page = LoadPage(index);
        int flags = FlagPrinting | (annotations ? FlagAnnot : 0) | (grayscale ? FlagGrayscale : 0);
        FPDF_RenderPage(hdc, page, x, y, w, h, rotate, flags);
    }
}
