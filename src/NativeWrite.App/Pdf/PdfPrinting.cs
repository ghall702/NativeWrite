using System.Runtime.InteropServices;
using NativeWrite.Pdf;
using NativeWrite.Pdf.Documents;

namespace NativeWrite.App.Pdf;

/// <summary>
/// Prints through the standard Windows print dialog and GDI: PDFium renders each page straight into
/// the printer's device context as vector output (text and ink stay sharp). With annotations,
/// NativeWrite ink is written into a temporary copy first so it prints as vectors too.
/// </summary>
internal static class PdfPrinting
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PRINTDLG
    {
        public int lStructSize; public nint hwndOwner; public nint hDevMode; public nint hDevNames; public nint hDC;
        public int Flags; public ushort nFromPage, nToPage, nMinPage, nMaxPage, nCopies;
        public nint hInstance; public nint lCustData; public nint lpfnPrintHook; public nint lpfnSetupHook;
        public nint lpPrintTemplateName; public nint lpSetupTemplateName; public nint hPrintTemplate; public nint hSetupTemplate;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DOCINFO { public int cbSize; public string lpszDocName; public string? lpszOutput; public string? lpszDatatype; public int fwType; }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, EntryPoint = "PrintDlgW")] private static extern bool PrintDlg(ref PRINTDLG pd);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern int StartDoc(nint hdc, ref DOCINFO di);
    [DllImport("gdi32.dll")] private static extern int EndDoc(nint hdc);
    [DllImport("gdi32.dll")] private static extern int AbortDoc(nint hdc);
    [DllImport("gdi32.dll")] private static extern int StartPage(nint hdc);
    [DllImport("gdi32.dll")] private static extern int EndPage(nint hdc);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(nint hdc, int index);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint hdc);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint h);

    private const int PD_RETURNDC = 0x100, PD_PAGENUMS = 0x2, PD_NOSELECTION = 0x4, PD_USEDEVMODECOPIESANDCOLLATE = 0x40000;
    private const int HORZRES = 8, VERTRES = 10;

    public static async Task<bool> PrintAsync(nint owner, PdfSession session, bool withAnnotations)
    {
        int pages = session.Document.PageCount;
        var pd = new PRINTDLG
        {
            lStructSize = Marshal.SizeOf<PRINTDLG>(), hwndOwner = owner, Flags = PD_RETURNDC | PD_NOSELECTION | PD_USEDEVMODECOPIESANDCOLLATE,
            nFromPage = 1, nToPage = (ushort)Math.Min(pages, ushort.MaxValue), nMinPage = 1, nMaxPage = (ushort)Math.Min(pages, ushort.MaxValue), nCopies = 1,
        };
        if (!PrintDlg(ref pd) || pd.hDC == 0) return false;
        int from = 0, to = pages - 1;
        if ((pd.Flags & PD_PAGENUMS) != 0) { from = Math.Max(0, pd.nFromPage - 1); to = Math.Min(pages - 1, pd.nToPage - 1); }
        var hdc = pd.hDC;
        try
        {
            await Task.Run(() =>
            {
                PdfDocument source = session.Document;
                PdfDocument? temp = null;
                if (withAnnotations && session.Layer.Pages.Any(p => !p.Strokes.IsEmpty))
                {
                    // A copy with NativeWrite ink as annotations, so it prints as vectors.
                    var path = Path.Combine(Path.GetTempPath(), $"nw-print-{Guid.NewGuid():N}.pdf");
                    session.Save(path, becomeDocumentPath: false);
                    temp = PdfDocument.Open(path);
                    source = temp;
                }
                try
                {
                    var di = new DOCINFO { cbSize = Marshal.SizeOf<DOCINFO>(), lpszDocName = session.Title };
                    if (StartDoc(hdc, ref di) <= 0) throw new IOException("The printer did not accept the job.");
                    int pw = GetDeviceCaps(hdc, HORZRES), ph = GetDeviceCaps(hdc, VERTRES);
                    for (int i = from; i <= to; i++)
                    {
                        var info = source.GetPage(i);
                        // Fit the page to the printable area, rotating landscape pages onto portrait paper.
                        bool rotate = (info.Width > info.Height) != (pw > ph);
                        float w = rotate ? info.Height : info.Width, h = rotate ? info.Width : info.Height;
                        float k = Math.Min(pw / w, ph / h);
                        int dw = (int)(w * k), dh = (int)(h * k);
                        StartPage(hdc);
                        source.RenderToDeviceContext(i, hdc, (pw - dw) / 2, (ph - dh) / 2, dw, dh, rotate ? 1 : 0, grayscale: false, annotations: withAnnotations);
                        EndPage(hdc);
                    }
                    EndDoc(hdc);
                }
                catch { AbortDoc(hdc); throw; }
                finally
                {
                    if (temp is not null) { var p = temp.FilePath; temp.Dispose(); try { if (p is not null) File.Delete(p); } catch { } }
                }
            });
            return true;
        }
        finally
        {
            DeleteDC(hdc);
            if (pd.hDevMode != 0) GlobalFree(pd.hDevMode);
            if (pd.hDevNames != 0) GlobalFree(pd.hDevNames);
        }
    }
}
