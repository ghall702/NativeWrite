using NativeWrite.App.Editor;
using NativeWrite.App.Rendering;
using NativeWrite.Export;

namespace NativeWrite.App.Services;

internal static class ExportService
{
    public static async Task ExportPdfAsync(EditorView view)
    {
        var doc = view.Controller.Doc;
        var path = await Pickers.PickSaveAsync(view.Shell.Hwnd, doc.Title, "PDF document", ".pdf");
        if (path is null) return;
        await view.Session.AutoSaver!.FlushAsync();
        var snap = doc.TakeSnapshot(includeAllPages: true);
        doc.MarkAllDirty(); // the snapshot above cleared flags; the autosaver will rewrite (cheap, keeps state honest)
        var file = view.Session.File!;
        try
        {
            await Task.Run(() =>
            {
                var exporter = new PdfExporter(id => file.GetAsset(id) is { } a ? (a.Data, a.Mime) : null, new WicImageDecoder());
                var tmp = path + ".tmp";
                using (var fs = File.Create(tmp)) exporter.Export(snap, fs);
                File.Move(tmp, path, overwrite: true);
            });
            view.ShowToast($"Exported {Path.GetFileName(path)}");
        }
        catch (Exception ex)
        {
            Log.Error("PDF export failed", ex);
            view.ShowToast("PDF export failed: " + ex.Message);
        }
    }

    public static async Task ExportPngAsync(EditorView view, int pageIndex)
    {
        var doc = view.Controller.Doc;
        var device = view.Canvas.Device;
        if (device is null) return;
        var path = await Pickers.PickSaveAsync(view.Shell.Hwnd, $"{doc.Title} - page {pageIndex + 1}", "PNG image", ".png");
        if (path is null) return;
        var page = doc.Pages[pageIndex];
        // 300 DPI equivalent for print quality.
        float px = page.Size.Width / 25.4f * 300f;
        var bytes = await PagePainter.RenderPngAsync(device, page, doc.Settings, view.Canvas.Images, px);
        await File.WriteAllBytesAsync(path, bytes);
        view.ShowToast($"Exported {Path.GetFileName(path)}");
    }

    public static async Task SaveCopyAsync(EditorView view)
    {
        var doc = view.Controller.Doc;
        var path = await Pickers.PickSaveAsync(view.Shell.Hwnd, doc.Title, "NativeWrite note", NativeWrite.Storage.AppPaths.NoteExtension);
        if (path is null) return;
        await view.Session.AutoSaver!.FlushAsync();
        await Task.Run(() => view.Session.File!.SaveCopyTo(path));
        view.ShowToast($"Saved a copy to {Path.GetFileName(path)}");
    }
}
