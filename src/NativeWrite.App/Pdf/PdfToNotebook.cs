using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Imaging;
using NativeWrite.Pdf;
using NativeWrite.Storage;

namespace NativeWrite.App.Pdf;

/// <summary>"Save as NativeWrite notebook": each PDF page becomes a locked page image with its ink on top.</summary>
internal static class PdfToNotebook
{
    public static string Create(PdfSession session, NoteLibrary library, string folder, int dpi = 150)
    {
        var file = library.CreateNote(folder, session.Title, PageSettings.Default with { AutoAddPages = false }, out var doc);
        try
        {
            var undo = new UndoManager(doc);
            for (int i = 0; i < session.Document.PageCount; i++)
            {
                var layerPage = session.Layer.Pages[i];
                using var px = session.Document.RenderPage(i, dpi / 72.0, NativeWrite.Pdf.Documents.RenderOptions.Export);
                if (px is null) continue;
                using var ms = new MemoryStream();
                var bytes = px.Span.ToArray();
                PngEncoder.EncodeBgra(ms, bytes, px.Width, px.Height, px.Stride);
                var png = ms.ToArray();
                var asset = file.PutAsset(png, "image/png", px.Width, px.Height);
                var page = i == 0 ? doc.Pages[0] : doc.CreateBlankPage();
                var cmds = new List<IDocumentCommand>();
                if (i > 0) cmds.Add(new InsertPageCommand(i, page));
                cmds.Add(new ResizePageCommand(page, layerPage.Size));
                cmds.Add(new ReplaceContentCommand("Page", page,
                    addStrokes: layerPage.Strokes.ToList(),
                    addImages: new[] { new ImageObject { AssetId = asset, Bounds = new RectF(0, 0, layerPage.Size.Width, layerPage.Size.Height), Locked = true, PixelWidth = px.Width, PixelHeight = px.Height } }));
                undo.Execute(new CompositeCommand("Page", cmds));
            }
            file.Save(doc.TakeSnapshot());
            return file.Path;
        }
        finally { file.Dispose(); }
    }
}
