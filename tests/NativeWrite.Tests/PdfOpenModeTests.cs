using NativeWrite.Core.Settings;

namespace NativeWrite.Tests;

public class PdfOpenModeTests
{
    [Fact]
    public void RememberedChoice_WinsOverTheDefault_PerFile()
    {
        var p = new AppPreferences();
        Assert.Equal(PdfOpenMode.Ask, p.PdfModeFor(@"C:\OneDrive\Master.pdf"));     // ask by default
        p.RememberPdfMode(@"C:\OneDrive\Master.pdf", PdfOpenMode.WorkOnCopy);
        Assert.Equal(PdfOpenMode.WorkOnCopy, p.PdfModeFor(@"c:\onedrive\MASTER.pdf")); // Windows paths: case-insensitive
        Assert.Equal(PdfOpenMode.Ask, p.PdfModeFor(@"C:\OneDrive\Other.pdf"));
        p.PdfOpenDefault = PdfOpenMode.EditOriginal;
        Assert.Equal(PdfOpenMode.EditOriginal, p.PdfModeFor(@"C:\OneDrive\Other.pdf"));
        p.RememberPdfMode(@"C:\OneDrive\Master.pdf", PdfOpenMode.Ask);                // forget one
        Assert.Equal(PdfOpenMode.EditOriginal, p.PdfModeFor(@"C:\OneDrive\Master.pdf"));

        p.RememberPdfMode(@"C:\a.pdf", PdfOpenMode.WorkOnCopy);
        var back = AppPreferences.Deserialize(p.Serialize());
        Assert.Equal(PdfOpenMode.EditOriginal, back.PdfOpenDefault);
        Assert.Equal(PdfOpenMode.WorkOnCopy, back.PdfModeFor(@"C:\a.pdf"));
    }

    [Fact]
    public void CopyGoesNextToTheMaster_WithADatedName_NeverOverwriting()
    {
        var dir = TestUtil.TempDir();
        var master = Path.Combine(dir, "Fractions worksheet.pdf");
        var day = new DateTime(2026, 12, 3, 9, 30, 0);
        var first = AppPreferences.PdfCopyPath(master, day, File.Exists);
        Assert.Equal(Path.Combine(dir, "Fractions worksheet (copy 3 Dec 2026).pdf"), first);
        File.WriteAllText(first, "x");
        var second = AppPreferences.PdfCopyPath(master, day, File.Exists);
        Assert.Equal(Path.Combine(dir, "Fractions worksheet (copy 3 Dec 2026) (2).pdf"), second);
        var elsewhere = AppPreferences.PdfCopyPath(master, day, File.Exists, folder: Path.Combine(dir, "PDF copies"));
        Assert.StartsWith(Path.Combine(dir, "PDF copies"), elsewhere);
    }
}
