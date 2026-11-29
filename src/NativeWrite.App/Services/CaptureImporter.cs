using System.Diagnostics;
using NativeWrite.App.Shell;
using NativeWrite.Core.Settings;

namespace NativeWrite.App.Services;

/// <summary>
/// Turns a capture from NativeWrite Capture into an annotatable page: brings the app
/// forward, inserts the screenshot (locked, full resolution, scaled to fit) into a new note
/// (default) or the current note, and re-selects the last pen so writing can start at once.
/// </summary>
internal static class CaptureImporter
{
    public static async Task ImportAsync(MainWindow shell, string pngPath, DateTime capturedUtc)
    {
        var sw = Stopwatch.StartNew();
        shell.BringToFront();
        byte[] bytes;
        try { bytes = await File.ReadAllBytesAsync(pngPath); }
        catch (Exception ex)
        {
            Log.Error("Capture file missing", ex);
            await shell.ShowMessageAsync("Screenshot", "The captured image could not be read.");
            return;
        }

        var prefs = shell.Prefs;
        // Presenting or editing slides: the screenshot becomes a new slide after the current one.
        if (shell.CurrentDocument is Presenter.PresentationView deck)
        {
            try
            {
                deck.InsertScreenshot(pngPath, newSlide: true);
                deck.Toast("Screenshot added as a new slide.");
            }
            catch (Exception ex)
            {
                Log.Error("Inserting screenshot into the presentation failed", ex);
                await shell.ShowMessageAsync("Screenshot", "The screenshot couldn't be added to this presentation.");
            }
            try { File.Delete(pngPath); } catch { }
            Log.Info($"Screenshot ready for annotation: {sw.ElapsedMilliseconds} ms in app, {(DateTime.UtcNow - capturedUtc).TotalMilliseconds:0} ms since capture");
            return;
        }
        // A PDF stays open: annotate the screenshot in a new window next to it.
        if (shell.CurrentDocument is not null && shell.CurrentEditor is null)
        {
            new MainWindow(new LaunchRequest(null, pngPath, null), secondary: true).Activate();
            return;
        }
        var editor = shell.CurrentEditor;
        if (prefs.ScreenshotDestination == ScreenshotDestination.CurrentNote && editor is not null)
        {
            var c = editor.Controller;
            var page = c.Doc.Pages[c.CurrentPageIndex];
            if (!page.IsEmpty)
            {
                c.AddPage(c.CurrentPageIndex + 1);
                page = c.Doc.Pages[c.CurrentPageIndex];
            }
            await editor.InsertImageBytesAsync(bytes, locked: true, prefs.ScreenshotLayout, page);
        }
        else
        {
            var folder = Path.Combine(shell.Library.Root, "Screenshots");
            Directory.CreateDirectory(folder);
            await shell.CreateNoteAsync(folder);
            editor = shell.CurrentEditor;
            if (editor is null) return;
            await editor.InsertImageBytesAsync(bytes, locked: true, prefs.ScreenshotLayout, editor.Controller.Doc.Pages[0]);
            editor.Controller.FitPage();
        }
        editor!.Controller.SetTool(prefs.LastPenTool);
        try { File.Delete(pngPath); } catch { }

        var total = (DateTime.UtcNow - capturedUtc).TotalMilliseconds;
        Log.Info($"Screenshot ready for annotation: {sw.ElapsedMilliseconds} ms in app, {total:0} ms since capture");
    }
}
