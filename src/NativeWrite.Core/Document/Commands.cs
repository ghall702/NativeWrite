using System.Collections.Immutable;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;

namespace NativeWrite.Core.Document;

/// <summary>A reversible edit to a document.</summary>
public interface IDocumentCommand
{
    string Name { get; }
    void Do(NoteDocument doc);
    void Undo(NoteDocument doc);
}

/// <summary>
/// Replaces a set of strokes/images on one page with another set. Covers adding ink,
/// erasing (whole or partial), lasso move/resize/delete, paste and image edits. Removed
/// items are reinserted at their original z-order positions on undo.
/// </summary>
public sealed class ReplaceContentCommand : IDocumentCommand
{
    private readonly Guid _pageId;
    private readonly IReadOnlyList<Stroke> _removeStrokes, _addStrokes;
    private readonly IReadOnlyList<ImageObject> _removeImages, _addImages;
    private List<(int Index, Stroke Item)>? _removedStrokeSlots;
    private List<(int Index, ImageObject Item)>? _removedImageSlots;
    private readonly int _insertStrokeIndex;

    public ReplaceContentCommand(string name, Page page,
        IReadOnlyList<Stroke>? removeStrokes = null, IReadOnlyList<Stroke>? addStrokes = null,
        IReadOnlyList<ImageObject>? removeImages = null, IReadOnlyList<ImageObject>? addImages = null,
        bool insertAtRemovedPosition = false)
    {
        Name = name;
        _pageId = page.Id;
        _removeStrokes = removeStrokes ?? Array.Empty<Stroke>();
        _addStrokes = addStrokes ?? Array.Empty<Stroke>();
        _removeImages = removeImages ?? Array.Empty<ImageObject>();
        _addImages = addImages ?? Array.Empty<ImageObject>();
        _insertStrokeIndex = -1;
        if (insertAtRemovedPosition && _removeStrokes.Count > 0)
        {
            int min = int.MaxValue;
            foreach (var s in _removeStrokes) { int i = page.Strokes.IndexOf(s); if (i >= 0 && i < min) min = i; }
            if (min != int.MaxValue) _insertStrokeIndex = min;
        }
    }

    public string Name { get; }
    public Guid PageId => _pageId;
    public IReadOnlyList<Stroke> AddedStrokes => _addStrokes;

    public void Do(NoteDocument doc)
    {
        var page = doc.FindPage(_pageId) ?? throw new InvalidOperationException("Page not found");
        if (_removeStrokes.Count > 0 || _addStrokes.Count > 0)
        {
            var list = page.Strokes;
            _removedStrokeSlots = new();
            var removeSet = _removeStrokes.Select(s => s.Id).ToHashSet();
            if (removeSet.Count > 0)
            {
                var b = list.ToBuilder();
                for (int i = b.Count - 1; i >= 0; i--)
                    if (removeSet.Contains(b[i].Id)) { _removedStrokeSlots.Add((i, b[i])); b.RemoveAt(i); }
                list = b.ToImmutable();
                _removedStrokeSlots.Reverse();
            }
            if (_addStrokes.Count > 0)
                list = _insertStrokeIndex >= 0 && _insertStrokeIndex <= list.Count
                    ? list.InsertRange(_insertStrokeIndex, _addStrokes)
                    : list.AddRange(_addStrokes);
            doc.SetStrokes(page, list);
        }
        if (_removeImages.Count > 0 || _addImages.Count > 0)
        {
            var list = page.Images;
            _removedImageSlots = new();
            var removeSet = _removeImages.Select(s => s.Id).ToHashSet();
            if (removeSet.Count > 0)
            {
                var b = list.ToBuilder();
                for (int i = b.Count - 1; i >= 0; i--)
                    if (removeSet.Contains(b[i].Id)) { _removedImageSlots.Add((i, b[i])); b.RemoveAt(i); }
                list = b.ToImmutable();
                _removedImageSlots.Reverse();
            }
            // Replacement images keep the slot of the image they replace (same id) where possible.
            foreach (var img in _addImages)
            {
                var slot = _removedImageSlots.FindIndex(s => s.Item.Id == img.Id);
                int idx = slot >= 0 ? Math.Min(_removedImageSlots[slot].Index, list.Count) : list.Count;
                list = list.Insert(idx, img);
            }
            doc.SetImages(page, list);
        }
    }

    public void Undo(NoteDocument doc)
    {
        var page = doc.FindPage(_pageId) ?? throw new InvalidOperationException("Page not found");
        if (_removeStrokes.Count > 0 || _addStrokes.Count > 0)
        {
            var addRefs = new HashSet<Stroke>(_addStrokes, ReferenceEqualityComparer.Instance);
            var b = page.Strokes.ToBuilder();
            b.RemoveAll(addRefs.Contains);
            foreach (var (index, item) in _removedStrokeSlots ?? new())
                b.Insert(Math.Min(index, b.Count), item);
            doc.SetStrokes(page, b.ToImmutable());
        }
        if (_removeImages.Count > 0 || _addImages.Count > 0)
        {
            var addRefs = new HashSet<ImageObject>(_addImages, ReferenceEqualityComparer.Instance);
            var b = page.Images.ToBuilder();
            b.RemoveAll(addRefs.Contains);
            foreach (var (index, item) in _removedImageSlots ?? new())
                b.Insert(Math.Min(index, b.Count), item);
            doc.SetImages(page, b.ToImmutable());
        }
    }
}

public sealed class InsertPageCommand(int index, Page page, string name = "Add page") : IDocumentCommand
{
    public string Name => name;
    public Page Page => page;
    public void Do(NoteDocument doc) => doc.InsertPage(index, page);
    public void Undo(NoteDocument doc) { int i = doc.IndexOf(page); if (i >= 0) doc.RemovePageAt(i); }
}

public sealed class DeletePageCommand(Page page) : IDocumentCommand
{
    private int _index = -1;
    private Page? _placeholder;
    public string Name => "Delete page";
    public void Do(NoteDocument doc)
    {
        _index = doc.IndexOf(page);
        if (_index < 0) return;
        doc.RemovePageAt(_index);
        if (doc.Pages.Count == 0)
        {
            // A document always has at least one page.
            _placeholder ??= doc.CreateBlankPage();
            doc.InsertPage(0, _placeholder);
        }
    }
    public void Undo(NoteDocument doc)
    {
        if (_index < 0) return;
        if (_placeholder is not null && doc.IndexOf(_placeholder) is var pi and >= 0) doc.RemovePageAt(pi);
        doc.InsertPage(_index, page);
    }
}

public sealed class MovePageCommand(int from, int to) : IDocumentCommand
{
    public string Name => "Move page";
    public void Do(NoteDocument doc) => doc.MovePage(from, to);
    public void Undo(NoteDocument doc) => doc.MovePage(to, from);
}

public sealed class SetTemplateCommand : IDocumentCommand
{
    private readonly List<(Guid PageId, string Old)> _old;
    private readonly string _new;
    private readonly PageSettings? _oldSettings;
    private readonly bool _setDefault;

    public SetTemplateCommand(NoteDocument doc, IEnumerable<Page> pages, string templateId, bool alsoForNewPages)
    {
        _old = pages.Select(p => (p.Id, p.TemplateId)).ToList();
        _new = templateId;
        _setDefault = alsoForNewPages;
        _oldSettings = doc.Settings;
    }

    public string Name => "Change template";
    public void Do(NoteDocument doc)
    {
        foreach (var (id, _) in _old) if (doc.FindPage(id) is { } p) doc.SetTemplate(p, _new);
        if (_setDefault) doc.ApplySettings(doc.Settings with { DefaultTemplateId = _new });
    }
    public void Undo(NoteDocument doc)
    {
        foreach (var (id, old) in _old) if (doc.FindPage(id) is { } p) doc.SetTemplate(p, old);
        if (_setDefault && _oldSettings is not null) doc.ApplySettings(doc.Settings with { DefaultTemplateId = _oldSettings.DefaultTemplateId });
    }
}

/// <summary>Changes document page settings. Orientation changes resize pages; content is untouched.</summary>
public sealed class ChangeSettingsCommand : IDocumentCommand
{
    private readonly PageSettings _old, _new;
    private readonly List<(Guid Id, SizeMm Old, SizeMm New)> _sizes = new();

    public ChangeSettingsCommand(NoteDocument doc, PageSettings newSettings)
    {
        _old = doc.Settings;
        _new = newSettings;
        bool orientationChanged = _old.Orientation != _new.Orientation;
        bool modeChanged = _old.Mode != _new.Mode;
        if (orientationChanged || modeChanged)
        {
            foreach (var p in doc.Pages)
            {
                var size = p.Size;
                if (orientationChanged) size = size.Rotated;
                if (modeChanged && _new.Mode == PageMode.IndividualPages)
                    size = _new.PageSize;
                if (modeChanged && _new.Mode == PageMode.Infinite)
                    size = new SizeMm(_new.PageSize.Width, MathF.Max(_new.PageSize.Height, p.ContentBounds.Bottom + 40));
                if (size != p.Size) _sizes.Add((p.Id, p.Size, size));
            }
        }
    }

    public string Name => "Page settings";
    public void Do(NoteDocument doc)
    {
        doc.ApplySettings(_new);
        foreach (var (id, _, n) in _sizes) if (doc.FindPage(id) is { } p) doc.SetPageSize(p, n);
    }
    public void Undo(NoteDocument doc)
    {
        doc.ApplySettings(_old);
        foreach (var (id, o, _) in _sizes) if (doc.FindPage(id) is { } p) doc.SetPageSize(p, o);
    }
}

public sealed class ResizePageCommand(Page page, SizeMm newSize) : IDocumentCommand
{
    private readonly SizeMm _old = page.Size;
    public string Name => "Extend page";
    public void Do(NoteDocument doc) => doc.SetPageSize(page, newSize);
    public void Undo(NoteDocument doc) => doc.SetPageSize(page, _old);
}

/// <summary>Groups several commands into one undo step.</summary>
public sealed class CompositeCommand(string name, IReadOnlyList<IDocumentCommand> commands) : IDocumentCommand
{
    public string Name => name;
    public IReadOnlyList<IDocumentCommand> Commands => commands;
    public void Do(NoteDocument doc) { foreach (var c in commands) c.Do(doc); }
    public void Undo(NoteDocument doc) { for (int i = commands.Count - 1; i >= 0; i--) commands[i].Undo(doc); }
}

/// <summary>Linear undo/redo history for one open document.</summary>
public sealed class UndoManager
{
    private readonly NoteDocument _doc;
    private readonly LinkedList<IDocumentCommand> _undo = new();
    private readonly Stack<IDocumentCommand> _redo = new();

    public UndoManager(NoteDocument doc, int limit = 300) { _doc = doc; Limit = limit; }

    public int Limit { get; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoName => _undo.Last?.Value.Name;
    public event Action? StateChanged;

    public void Execute(IDocumentCommand cmd)
    {
        cmd.Do(_doc);
        Push(cmd);
    }

    /// <summary>Records a command whose effect has already been applied.</summary>
    public void Push(IDocumentCommand cmd)
    {
        _undo.AddLast(cmd);
        if (_undo.Count > Limit) _undo.RemoveFirst();
        _redo.Clear();
        StateChanged?.Invoke();
    }

    public IDocumentCommand? Undo()
    {
        if (_undo.Last is not { } node) return null;
        _undo.RemoveLast();
        node.Value.Undo(_doc);
        _redo.Push(node.Value);
        StateChanged?.Invoke();
        return node.Value;
    }

    public IDocumentCommand? Redo()
    {
        if (!_redo.TryPop(out var cmd)) return null;
        cmd.Do(_doc);
        _undo.AddLast(cmd);
        StateChanged?.Invoke();
        return cmd;
    }

    public void Clear() { _undo.Clear(); _redo.Clear(); StateChanged?.Invoke(); }
}
