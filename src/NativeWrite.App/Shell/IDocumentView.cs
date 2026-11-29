using NativeWrite.Core.Document;

namespace NativeWrite.App.Shell;

/// <summary>A screen showing one open document (notebook, PDF or presentation).</summary>
public interface IDocumentView
{
    DocumentKind Kind { get; }
    string Title { get; }
    string? Path { get; }
    bool HasUnsavedChanges { get; }
    /// <summary>Asks to save if needed. Returns false when the user cancels closing.</summary>
    Task<bool> ConfirmCloseAsync();
    /// <summary>Releases engines and files.</summary>
    ValueTask DisposeAsync();
}
