using NativeWrite.Core.Document;
using NativeWrite.Storage;

namespace NativeWrite.App.Editor;

/// <summary>An open note: document, backing file, undo history and autosave.</summary>
public sealed class EditorSession : IAsyncDisposable
{
    public EditorSession(NoteDocument document, NoteFile file, Action<Action> ui)
    {
        Document = document;
        File = file;
        Undo = new UndoManager(document);
        AutoSaver = new AutoSaver(document, file, ui);
    }

    public NoteDocument Document { get; }
    public NoteFile File { get; }
    public UndoManager Undo { get; }
    public AutoSaver AutoSaver { get; }
    public string Path => File.Path;

    public async ValueTask DisposeAsync()
    {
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
