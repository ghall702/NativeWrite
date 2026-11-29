using NativeWrite.Core.Document;

namespace NativeWrite.Storage;

public sealed record NoteEntry(string Path, string Title, string FolderPath, DateTime CreatedUtc, DateTime ModifiedUtc,
    int PageCount, Guid Id)
{
    public string FileName => System.IO.Path.GetFileName(Path);
}

public sealed record FolderEntry(string Path, string Name, string RelativePath, int Depth);

/// <summary>
/// The note library is a plain folder tree chosen by the user (default Documents\NativeWrite).
/// Sub-folders are library folders; each note is one <c>.nwnote</c> file whose name is the
/// note title. Because the folder is the single source of truth, the whole library can be
/// moved to another drive or computer and opened as-is.
/// </summary>
public sealed class NoteLibrary : IDisposable
{
    private readonly LibraryIndex _index;
    private FileSystemWatcher? _watcher;

    public NoteLibrary(string root, LibraryIndex? index = null)
    {
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
        _index = index ?? new LibraryIndex(null);
    }

    public string Root { get; }
    public string TrashPath => Path.Combine(Root, AppPaths.TrashFolderName);

    /// <summary>Raised (on a thread-pool thread) when files change outside the app.</summary>
    public event Action? ExternallyChanged;

    public void StartWatching()
    {
        if (_watcher is not null) return;
        _watcher = new FileSystemWatcher(Root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
        FileSystemEventHandler h = (_, e) =>
        {
            if (e.FullPath.EndsWith(AppPaths.NoteExtension, StringComparison.OrdinalIgnoreCase) || Directory.Exists(e.FullPath))
                ExternallyChanged?.Invoke();
        };
        _watcher.Created += h; _watcher.Deleted += h; _watcher.Changed += h;
        _watcher.Renamed += (_, _) => ExternallyChanged?.Invoke();
        _watcher.EnableRaisingEvents = true;
    }

    // ---- Queries -----------------------------------------------------------------------------

    public IReadOnlyList<FolderEntry> GetFolders()
    {
        var list = new List<FolderEntry>();
        void Walk(string dir, int depth)
        {
            IEnumerable<string> subs;
            try { subs = Directory.EnumerateDirectories(dir).OrderBy(d => d, StringComparer.CurrentCultureIgnoreCase).ToList(); }
            catch (UnauthorizedAccessException) { return; }
            foreach (var d in subs)
            {
                var name = Path.GetFileName(d);
                if (name.StartsWith('.')) continue; // .trash and other internal folders
                list.Add(new FolderEntry(d, name, Path.GetRelativePath(Root, d), depth));
                Walk(d, depth + 1);
            }
        }
        Walk(Root, 0);
        return list;
    }

    /// <summary>Notes in a folder (or the whole library when folder is null), newest first.</summary>
    public IReadOnlyList<NoteEntry> GetNotes(string? folder = null, bool recursive = true, string? search = null)
    {
        var dir = folder ?? Root;
        if (!Directory.Exists(dir)) return Array.Empty<NoteEntry>();
        var opts = new EnumerationOptions { RecurseSubdirectories = recursive, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        var result = new List<NoteEntry>();
        foreach (var file in Directory.EnumerateFiles(dir, "*" + AppPaths.NoteExtension, opts))
        {
            if (IsInTrash(file)) continue;
            if (search is { Length: > 0 } && !Path.GetFileNameWithoutExtension(file).Contains(search, StringComparison.CurrentCultureIgnoreCase))
                continue;
            var entry = _index.Get(file, Root);
            if (entry is not null) result.Add(entry);
        }
        result.Sort((a, b) => b.ModifiedUtc.CompareTo(a.ModifiedUtc));
        return result;
    }

    public IReadOnlyList<NoteEntry> GetTrash()
    {
        if (!Directory.Exists(TrashPath)) return Array.Empty<NoteEntry>();
        return Directory.EnumerateFiles(TrashPath, "*" + AppPaths.NoteExtension, SearchOption.AllDirectories)
            .Select(f => _index.Get(f, Root)).OfType<NoteEntry>()
            .OrderByDescending(e => e.ModifiedUtc).ToList();
    }

    public byte[]? GetThumbnail(string notePath) => _index.GetThumbnail(notePath);

    private bool IsInTrash(string path) => path.StartsWith(TrashPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    // ---- Notes -------------------------------------------------------------------------------

    public NoteFile CreateNote(string? folder, string title, PageSettings settings, out NoteDocument document)
    {
        folder ??= Root;
        var path = UniquePath(folder, title);
        document = NoteDocument.CreateNew(Path.GetFileNameWithoutExtension(path), settings);
        return NoteFile.Create(path, document);
    }

    /// <summary>Renames a note file (the title is the file name). Returns the new path.</summary>
    public string RenameNote(string path, string newTitle)
    {
        var dir = Path.GetDirectoryName(path)!;
        if (string.Equals(Path.GetFileNameWithoutExtension(path), SanitizeName(newTitle), StringComparison.Ordinal)) return path;
        var target = UniquePath(dir, newTitle, except: path);
        File.Move(path, target);
        _index.Forget(path);
        return target;
    }

    public string DuplicateNote(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        var target = UniquePath(dir, Path.GetFileNameWithoutExtension(path) + " (copy)");
        using (var src = NoteFile.Open(path)) src.SaveCopyTo(target);
        // Give the copy its own identity and timestamps.
        using (var copy = NoteFile.Open(target))
        {
            var doc = copy.Load();
            var fresh = NoteDocument.Restore(Guid.NewGuid(), Path.GetFileNameWithoutExtension(target), DateTime.UtcNow, DateTime.UtcNow,
                doc.Settings, doc.View, doc.Pages, null);
            copy.Save(fresh.TakeSnapshot(includeAllPages: false) with { StructureDirty = false, MetadataDirty = true });
        }
        return target;
    }

    public string MoveNote(string path, string targetFolder)
    {
        Directory.CreateDirectory(targetFolder);
        var target = UniquePath(targetFolder, Path.GetFileNameWithoutExtension(path), except: path);
        if (string.Equals(target, path, StringComparison.OrdinalIgnoreCase)) return path;
        File.Move(path, target);
        _index.Forget(path);
        return target;
    }

    /// <summary>Moves a note into the library's trash folder (portable with the library).</summary>
    public string DeleteNote(string path)
    {
        Directory.CreateDirectory(TrashPath);
        TryHide(TrashPath);
        var target = UniquePath(TrashPath, Path.GetFileNameWithoutExtension(path));
        File.Move(path, target);
        _index.Forget(path);
        return target;
    }

    public string RestoreNote(string trashedPath, string? folder = null)
    {
        var target = UniquePath(folder ?? Root, Path.GetFileNameWithoutExtension(trashedPath));
        File.Move(trashedPath, target);
        _index.Forget(trashedPath);
        return target;
    }

    public void EmptyTrash()
    {
        if (Directory.Exists(TrashPath)) Directory.Delete(TrashPath, recursive: true);
    }

    // ---- Folders -----------------------------------------------------------------------------

    public string CreateFolder(string? parent, string name)
    {
        var path = UniqueDirectory(parent ?? Root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    public string RenameFolder(string path, string newName)
    {
        var target = UniqueDirectory(Path.GetDirectoryName(path)!, newName);
        Directory.Move(path, target);
        return target;
    }

    public string MoveFolder(string path, string newParent)
    {
        if (Path.GetFullPath(newParent).StartsWith(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A folder cannot be moved into itself.");
        var target = UniqueDirectory(newParent, Path.GetFileName(path));
        Directory.Move(path, target);
        return target;
    }

    public string DeleteFolder(string path)
    {
        Directory.CreateDirectory(TrashPath);
        TryHide(TrashPath);
        var target = UniqueDirectory(TrashPath, Path.GetFileName(path));
        Directory.Move(path, target);
        return target;
    }

    // ---- Helpers -----------------------------------------------------------------------------

    public static string SanitizeName(string title)
    {
        title = string.IsNullOrWhiteSpace(title) ? "Untitled note" : title.Trim();
        var invalid = Path.GetInvalidFileNameChars().Concat(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }).ToHashSet();
        var chars = title.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray();
        var s = new string(chars).TrimEnd('.', ' ');
        if (s.Length > 120) s = s[..120];
        string[] reserved = { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "LPT1", "LPT2", "LPT3" };
        if (reserved.Contains(s.ToUpperInvariant())) s = "_" + s;
        return s.Length == 0 ? "Untitled note" : s;
    }

    public static string UniquePath(string folder, string title, string? except = null)
    {
        var name = SanitizeName(title);
        var candidate = Path.Combine(folder, name + AppPaths.NoteExtension);
        for (int i = 2; File.Exists(candidate) && !string.Equals(candidate, except, StringComparison.OrdinalIgnoreCase); i++)
            candidate = Path.Combine(folder, $"{name} ({i}){AppPaths.NoteExtension}");
        return candidate;
    }

    private static string UniqueDirectory(string parent, string name)
    {
        name = SanitizeName(name);
        var candidate = Path.Combine(parent, name);
        for (int i = 2; Directory.Exists(candidate) || File.Exists(candidate); i++) candidate = Path.Combine(parent, $"{name} ({i})");
        return candidate;
    }

    private static void TryHide(string dir)
    {
        try { if (OperatingSystem.IsWindows()) File.SetAttributes(dir, File.GetAttributes(dir) | FileAttributes.Hidden); } catch { }
    }

    public void Dispose() => _watcher?.Dispose();
}
