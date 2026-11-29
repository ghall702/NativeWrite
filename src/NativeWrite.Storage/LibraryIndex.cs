using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace NativeWrite.Storage;

/// <summary>
/// Per-device cache of note metadata and thumbnails so the library opens instantly without
/// opening every note file. Purely a cache: entries are validated against file size and
/// modification time, and the file can be deleted at any time.
/// </summary>
public sealed class LibraryIndex : IDisposable
{
    private readonly SqliteConnection? _db;
    private readonly ConcurrentDictionary<string, (long Size, DateTime Mtime, NoteEntry Entry)> _memory = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public LibraryIndex(string? dbPath)
    {
        if (dbPath is null) return;
        try
        {
            _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString());
            _db.Open();
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS notes(path TEXT PRIMARY KEY COLLATE NOCASE, size INTEGER, mtime TEXT, id TEXT,
                    created TEXT, modified TEXT, pages INTEGER, thumb BLOB);
                """;
            cmd.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
            // A broken cache is simply rebuilt.
            _db?.Dispose();
            try { File.Delete(dbPath); } catch { }
            _db = null;
        }
    }

    public NoteEntry? Get(string path, string root)
    {
        FileInfo fi;
        try { fi = new FileInfo(path); if (!fi.Exists) return null; } catch { return null; }
        var folder = Path.GetDirectoryName(path)!;
        if (_memory.TryGetValue(path, out var m) && m.Size == fi.Length && m.Mtime == fi.LastWriteTimeUtc)
            return m.Entry with { Title = Path.GetFileNameWithoutExtension(path), FolderPath = folder };

        if (_db is not null)
        {
            lock (_gate)
            {
                using var q = _db.CreateCommand();
                q.CommandText = "SELECT size, mtime, id, created, modified, pages FROM notes WHERE path = $p";
                q.Parameters.AddWithValue("$p", path);
                using var r = q.ExecuteReader();
                if (r.Read() && r.GetInt64(0) == fi.Length && r.GetString(1) == fi.LastWriteTimeUtc.ToString("O", CultureInfo.InvariantCulture))
                {
                    var e = new NoteEntry(path, Path.GetFileNameWithoutExtension(path), folder,
                        DateTime.Parse(r.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                        DateTime.Parse(r.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                        r.GetInt32(5), Guid.TryParse(r.GetString(2), out var g) ? g : Guid.Empty);
                    _memory[path] = (fi.Length, fi.LastWriteTimeUtc, e);
                    return e;
                }
            }
        }

        try
        {
            var meta = NoteFile.ReadMetadata(path);
            var thumb = NoteFile.ReadThumbnail(path);
            var entry = new NoteEntry(path, meta.Title, folder, meta.CreatedUtc, meta.ModifiedUtc, meta.PageCount, meta.Id);
            _memory[path] = (fi.Length, fi.LastWriteTimeUtc, entry);
            Store(path, fi, entry, thumb);
            return entry;
        }
        catch (Exception)
        {
            return null; // unreadable / locked / foreign file: skip
        }
    }

    public byte[]? GetThumbnail(string path)
    {
        if (_db is not null)
        {
            lock (_gate)
            {
                using var q = _db.CreateCommand();
                q.CommandText = "SELECT thumb FROM notes WHERE path = $p";
                q.Parameters.AddWithValue("$p", path);
                if (q.ExecuteScalar() is byte[] b) return b;
            }
        }
        try { return NoteFile.ReadThumbnail(path); } catch { return null; }
    }

    public void Forget(string path)
    {
        _memory.TryRemove(path, out _);
        if (_db is null) return;
        lock (_gate)
        {
            using var d = _db.CreateCommand();
            d.CommandText = "DELETE FROM notes WHERE path = $p";
            d.Parameters.AddWithValue("$p", path);
            d.ExecuteNonQuery();
        }
    }

    private void Store(string path, FileInfo fi, NoteEntry e, byte[]? thumb)
    {
        if (_db is null) return;
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO notes(path, size, mtime, id, created, modified, pages, thumb) VALUES($p,$s,$m,$id,$c,$mod,$pg,$t)
                ON CONFLICT(path) DO UPDATE SET size=excluded.size, mtime=excluded.mtime, id=excluded.id, created=excluded.created,
                    modified=excluded.modified, pages=excluded.pages, thumb=excluded.thumb
                """;
            cmd.Parameters.AddWithValue("$p", path);
            cmd.Parameters.AddWithValue("$s", fi.Length);
            cmd.Parameters.AddWithValue("$m", fi.LastWriteTimeUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$id", e.Id.ToString());
            cmd.Parameters.AddWithValue("$c", e.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$mod", e.ModifiedUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$pg", e.PageCount);
            cmd.Parameters.AddWithValue("$t", (object?)thumb ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    public void Dispose() => _db?.Dispose();
}
