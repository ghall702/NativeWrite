using NativeWrite.Core.Document;
using NativeWrite.Storage;

namespace NativeWrite.App.Editor;

/// <summary>An open note: document, backing file, undo history and autosave.</summary>
public sealed class EditorSession : IAsyncDisposable
{
    public EditorSession(NoteDocument document, NoteFile? file, Action<Action> ui)
    {
        Document = document;
        File = file;
        Undo = new UndoManager(document);
        AutoSaver = file is null ? null : new AutoSaver(document, file, ui);
    }

    /// <summary>An ink layer over an external document (PDF, slides): no .nwnote file, no autosave.</summary>
    public static EditorSession ForLayer(NoteDocument layer) => new(layer, null, _ => { });

    public NoteDocument Document { get; }
    /// <summary>Backing notebook file (null for annotation layers, which their owner saves).</summary>
    public NoteFile? File { get; }
    public UndoManager Undo { get; }
    public AutoSaver? AutoSaver { get; }
    public string Path => File?.Path ?? "";

    public async ValueTask DisposeAsync()
    {
        if (AutoSaver is null || File is null) return;
        await AutoSaver.DisposeAsync();
        // Persist the view position even when content is unchanged.
        try { File.Save(Document.TakeSnapshot()); } catch (Exception ex) { Services.Log.Error("Final save failed", ex); }
        try
        {
            var referenced = Document.Pages.SelectMany(p => p.Images).Select(i => i.AssetId).ToHashSet();
            await Task.Run(() => File.CollectUnusedAssets(referenced));
        }
        catch (Exception ex) { Services.Log.Error("Asset cleanup failed", ex); }
        File.Dispose();
    }
}
