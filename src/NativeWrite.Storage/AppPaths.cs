namespace NativeWrite.Storage;

/// <summary>
/// Well-known locations. The note library (user content) is portable and user-relocatable;
/// app data (preferences, caches, capture inbox, logs) is per-device.
/// </summary>
public static class AppPaths
{
    public const string NoteExtension = ".nwnote";
    public const string TrashFolderName = ".trash";

    /// <summary>Overridable for tests and portable installs.</summary>
    public static string? AppDataOverride { get; set; }

    public static string AppData => Ensure(AppDataOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NativeWrite"));

    public static string PreferencesFile => Path.Combine(AppData, "preferences.json");
    public static string LibraryIndexFile => Path.Combine(AppData, "library-index.db");
    public static string Logs => Ensure(Path.Combine(AppData, "Logs"));

    public static string DefaultLibrary
    {
        get
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(docs)) docs = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(docs, "NativeWrite");
        }
    }

    public static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}

public static class AtomicFile
{
    /// <summary>Writes via a temp file and atomic rename so readers never see a partial file.</summary>
    public static void WriteAllText(string path, string contents)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(tmp, contents);
        File.Move(tmp, path, overwrite: true);
    }

    public static void WriteAllBytes(string path, ReadOnlySpan<byte> bytes)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.WriteThrough))
            fs.Write(bytes);
        File.Move(tmp, path, overwrite: true);
    }
}
