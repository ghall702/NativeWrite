using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Serialization;
using NativeWrite.Core.Settings;

namespace NativeWrite.Storage;

public sealed record NoteMetadata(Guid Id, string Title, DateTime CreatedUtc, DateTime ModifiedUtc, int PageCount,
    int FormatVersion, string AppVersion);

public sealed class NoteFormatException(string message) : Exception(message);

/// <summary>
/// A NativeWrite note on disk (<c>*.nwnote</c>): one portable, self-contained file holding
/// metadata (title, created, modified, versions, page settings), pages, embedded images and
/// a thumbnail. Internally an SQLite database in rollback-journal mode, giving
///  • atomic, incremental saves (only changed pages are rewritten),
///  • crash safety (an interrupted save rolls back on next open),
///  • a single file at rest that can be copied, backed up or synced like any document.
/// All members are thread-safe; saves typically run on a background thread.
/// </summary>
public sealed class NoteFile : IDisposable
{
    public const int FormatVersion = 1;
    private const int ApplicationId = 0x4E575254; // "NWRT"
    public static string AppVersion => typeof(NoteFile).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";

    private readonly object _gate = new();
    private SqliteConnection _conn;

    private NoteFile(string path, SqliteConnection conn)
    {
        Path = path;
        _conn = conn;
    }

    public string Path { get; private set; }

    private static SqliteConnection Connect(string path, bool readOnly = false)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false, // release the file handle as soon as the note is closed
        }.ToString();
        var c = new SqliteConnection(cs);
        c.Open();
        if (!readOnly)
        {
            // Rollback journal (not WAL) so a closed note is always exactly one file.
            Exec(c, "PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON;");
        }
        return c;
    }

    public static NoteFile Create(string path, NoteDocument doc)
    {
        if (File.Exists(path)) throw new IOException($"A note already exists at {path}");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        var c = Connect(path);
        Exec(c, $"PRAGMA application_id={ApplicationId}; PRAGMA user_version={FormatVersion};");
        Exec(c, """
            CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE pages(
                id BLOB PRIMARY KEY, ordinal INTEGER NOT NULL,
                width_mm REAL NOT NULL, height_mm REAL NOT NULL,
                template TEXT NOT NULL, background INTEGER NULL,
                revision INTEGER NOT NULL DEFAULT 0, modified_utc TEXT NOT NULL,
                content BLOB NOT NULL);
            CREATE TABLE assets(id TEXT PRIMARY KEY, mime TEXT NOT NULL, width INTEGER NOT NULL, height INTEGER NOT NULL,
                created_utc TEXT NOT NULL, data BLOB NOT NULL);
            CREATE TABLE thumbnail(id INTEGER PRIMARY KEY CHECK(id = 1), png BLOB NOT NULL);
            """);
        var f = new NoteFile(path, c);
        doc.MarkAllDirty();
        f.Save(doc.TakeSnapshot(includeAllPages: true));
        return f;
    }

    public static NoteFile Open(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Note not found", path);
        var c = Connect(path);
        try
        {
            int appId = Convert.ToInt32(Scalar(c, "PRAGMA application_id"));
            int ver = Convert.ToInt32(Scalar(c, "PRAGMA user_version"));
            if (appId != ApplicationId) throw new NoteFormatException("This file is not a NativeWrite note.");
            if (ver > FormatVersion)
                throw new NoteFormatException($"This note was created by a newer version of NativeWrite (format {ver}). Please update.");
            Migrate(c, ver);
        }
        catch { c.Dispose(); throw; }
        return new NoteFile(path, c);
    }

    private static void Migrate(SqliteConnection c, int from)
    {
        // Future schema upgrades go here, each in its own transaction:
        // if (from < 2) { ...; Exec(c, "PRAGMA user_version=2"); }
    }

    /// <summary>Reads metadata without loading content (used by the library scanner).</summary>
    public static NoteMetadata ReadMetadata(string path)
    {
        using var c = Connect(path, readOnly: true);
        if (Convert.ToInt32(Scalar(c, "PRAGMA application_id")) != ApplicationId)
            throw new NoteFormatException("Not a NativeWrite note.");
        var meta = ReadMeta(c);
        int pages = Convert.ToInt32(Scalar(c, "SELECT COUNT(*) FROM pages"));
        return ToMetadata(meta, pages, path);
    }

    public static byte[]? ReadThumbnail(string path)
    {
        using var c = Connect(path, readOnly: true);
        return Scalar(c, "SELECT png FROM thumbnail WHERE id = 1") as byte[];
    }

    private static NoteMetadata ToMetadata(Dictionary<string, string> m, int pages, string path) => new(
        Guid.TryParse(m.GetValueOrDefault("id"), out var id) ? id : Guid.Empty,
        System.IO.Path.GetFileNameWithoutExtension(path),
        ParseDate(m.GetValueOrDefault("created_utc")),
        ParseDate(m.GetValueOrDefault("modified_utc")),
        pages,
        int.TryParse(m.GetValueOrDefault("format_version"), out var fv) ? fv : 1,
        m.GetValueOrDefault("app_version") ?? "");

    public NoteMetadata Metadata
    {
        get { lock (_gate) return ToMetadata(ReadMeta(_conn), Convert.ToInt32(Scalar(_conn, "SELECT COUNT(*) FROM pages")), Path); }
    }

    /// <summary>Loads the complete document. The title is the file name (Explorer renames are respected).</summary>
    public NoteDocument Load()
    {
        lock (_gate)
        {
            var m = ReadMeta(_conn);
            var settings = TryJson(m.GetValueOrDefault("settings"), PreferencesJsonContext.Default.PageSettings) ?? PageSettings.Default;
            var view = TryJson(m.GetValueOrDefault("view"), PreferencesJsonContext.Default.ViewState) ?? new ViewState();
            var pages = new List<Page>();
            using (var cmd = _conn.CreateCommand())
            {
                cmd.CommandText = "SELECT id, width_mm, height_mm, template, background, revision, content FROM pages ORDER BY ordinal";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var id = new Guid((byte[])r[0]);
                    var size = new SizeMm((float)r.GetDouble(1), (float)r.GetDouble(2));
                    string template = r.GetString(3);
                    ArgbColor? bg = r.IsDBNull(4) ? null : new ArgbColor((uint)r.GetInt64(4));
                    long rev = r.GetInt64(5);
                    var (strokes, images) = PageCodec.Decode((byte[])r[6]);
                    pages.Add(Page.Restore(id, size, template, bg, strokes, images, rev));
                }
            }
            var doc = NoteDocument.Restore(
                Guid.TryParse(m.GetValueOrDefault("id"), out var nid) ? nid : Guid.NewGuid(),
                System.IO.Path.GetFileNameWithoutExtension(Path),
                ParseDate(m.GetValueOrDefault("created_utc")),
                ParseDate(m.GetValueOrDefault("modified_utc")),
                settings, view, pages, null);
            return doc;
        }
    }

    /// <summary>Atomically writes a document snapshot (only dirty pages are re-encoded).</summary>
    public void Save(DocumentSnapshot snap)
    {
        // Encode outside the lock: CPU work that does not touch the connection.
        var encoded = snap.Pages.Where(p => p.ContentDirty)
            .Select(p => (Page: p, Blob: PageCodec.Encode(p.Strokes, p.Images))).ToList();

        lock (_gate)
        {
            using var tx = _conn.BeginTransaction();
            var now = DateTime.UtcNow;
            void Meta(string k, string v)
            {
                using var cmd = _conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO meta(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value";
                cmd.Parameters.AddWithValue("$k", k);
                cmd.Parameters.AddWithValue("$v", v);
                cmd.ExecuteNonQuery();
            }
            Meta("format", "NativeWrite note");
            Meta("format_version", FormatVersion.ToString(CultureInfo.InvariantCulture));
            Meta("app_version", AppVersion);
            Meta("id", snap.Id.ToString());
            Meta("title", snap.Title);
            Meta("created_utc", snap.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
            Meta("modified_utc", snap.ModifiedUtc.ToString("O", CultureInfo.InvariantCulture));
            Meta("settings", JsonSerializer.Serialize(snap.Settings, PreferencesJsonContext.Default.PageSettings));
            Meta("view", JsonSerializer.Serialize(snap.View, PreferencesJsonContext.Default.ViewState));
            Meta("page_count", snap.Pages.Count.ToString(CultureInfo.InvariantCulture));

            foreach (var (p, blob) in encoded)
            {
                using var cmd = _conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO pages(id, ordinal, width_mm, height_mm, template, background, revision, modified_utc, content)
                    VALUES($id, $o, $w, $h, $t, $bg, $rev, $mod, $c)
                    ON CONFLICT(id) DO UPDATE SET ordinal=excluded.ordinal, width_mm=excluded.width_mm, height_mm=excluded.height_mm,
                        template=excluded.template, background=excluded.background, revision=excluded.revision,
                        modified_utc=excluded.modified_utc, content=excluded.content
                    """;
                cmd.Parameters.AddWithValue("$id", p.Id.ToByteArray());
                cmd.Parameters.AddWithValue("$o", p.Ordinal);
                cmd.Parameters.AddWithValue("$w", p.Size.Width);
                cmd.Parameters.AddWithValue("$h", p.Size.Height);
                cmd.Parameters.AddWithValue("$t", p.TemplateId);
                cmd.Parameters.AddWithValue("$bg", p.Background.HasValue ? (long)p.Background.Value.Value : DBNull.Value);
                cmd.Parameters.AddWithValue("$rev", p.Revision);
                cmd.Parameters.AddWithValue("$mod", now.ToString("O", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("$c", blob);
                cmd.ExecuteNonQuery();
            }

            // Structure, appearance or order may change without content changes; keep rows in sync.
            if (snap.StructureDirty || snap.Pages.Any(p => !p.ContentDirty))
            {
                var keep = snap.Pages.Select(p => p.Id).ToHashSet();
                var existing = new List<Guid>();
                using (var q = _conn.CreateCommand())
                {
                    q.Transaction = tx;
                    q.CommandText = "SELECT id FROM pages";
                    using var r = q.ExecuteReader();
                    while (r.Read()) existing.Add(new Guid((byte[])r[0]));
                }
                foreach (var id in existing.Where(id => !keep.Contains(id)))
                {
                    using var d = _conn.CreateCommand();
                    d.Transaction = tx;
                    d.CommandText = "DELETE FROM pages WHERE id = $id";
                    d.Parameters.AddWithValue("$id", id.ToByteArray());
                    d.ExecuteNonQuery();
                }
                foreach (var p in snap.Pages.Where(p => !p.ContentDirty))
                {
                    using var u = _conn.CreateCommand();
                    u.Transaction = tx;
                    u.CommandText = "UPDATE pages SET ordinal=$o, width_mm=$w, height_mm=$h, template=$t, background=$bg WHERE id=$id";
                    u.Parameters.AddWithValue("$id", p.Id.ToByteArray());
                    u.Parameters.AddWithValue("$o", p.Ordinal);
                    u.Parameters.AddWithValue("$w", p.Size.Width);
                    u.Parameters.AddWithValue("$h", p.Size.Height);
                    u.Parameters.AddWithValue("$t", p.TemplateId);
                    u.Parameters.AddWithValue("$bg", p.Background.HasValue ? (long)p.Background.Value.Value : DBNull.Value);
                    u.ExecuteNonQuery();
                }
            }
            tx.Commit();
        }
        MirrorFileTimes(snap.CreatedUtc, snap.ModifiedUtc);
    }

    /// <summary>Keeps Explorer's created/modified columns consistent with the note's metadata.</summary>
    private void MirrorFileTimes(DateTime created, DateTime modified)
    {
        try
        {
            File.SetCreationTimeUtc(Path, DateTime.SpecifyKind(created, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(Path, DateTime.SpecifyKind(modified, DateTimeKind.Utc));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (PlatformNotSupportedException) { }
    }

    // ---- Assets ------------------------------------------------------------------------------

    public static string ComputeAssetId(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    /// <summary>Stores an image inside the note (deduplicated by content hash). Returns the asset id.</summary>
    public string PutAsset(ReadOnlySpan<byte> data, string mime, int width, int height)
    {
        string id = ComputeAssetId(data);
        var bytes = data.ToArray();
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "INSERT OR IGNORE INTO assets(id, mime, width, height, created_utc, data) VALUES($id, $m, $w, $h, $c, $d)";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$m", mime);
            cmd.Parameters.AddWithValue("$w", width);
            cmd.Parameters.AddWithValue("$h", height);
            cmd.Parameters.AddWithValue("$c", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$d", bytes);
            cmd.ExecuteNonQuery();
        }
        return id;
    }

    public (byte[] Data, string Mime)? GetAsset(string id)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT data, mime FROM assets WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ((byte[])r[0], r.GetString(1)) : null;
        }
    }

    /// <summary>Removes assets no longer referenced by any page (run when closing).</summary>
    public int CollectUnusedAssets(IEnumerable<string> referencedIds)
    {
        var keep = referencedIds.ToHashSet();
        lock (_gate)
        {
            var all = new List<string>();
            using (var q = _conn.CreateCommand())
            {
                q.CommandText = "SELECT id FROM assets";
                using var r = q.ExecuteReader();
                while (r.Read()) all.Add(r.GetString(0));
            }
            int n = 0;
            foreach (var id in all.Where(a => !keep.Contains(a)))
            {
                using var d = _conn.CreateCommand();
                d.CommandText = "DELETE FROM assets WHERE id = $id";
                d.Parameters.AddWithValue("$id", id);
                n += d.ExecuteNonQuery();
            }
            return n;
        }
    }

    public void SetThumbnail(byte[] png)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "INSERT INTO thumbnail(id, png) VALUES(1, $p) ON CONFLICT(id) DO UPDATE SET png = excluded.png";
            cmd.Parameters.AddWithValue("$p", png);
            cmd.ExecuteNonQuery();
        }
    }

    public byte[]? GetThumbnail()
    {
        lock (_gate) return Scalar(_conn, "SELECT png FROM thumbnail WHERE id = 1") as byte[];
    }

    /// <summary>Writes a consistent, compacted copy of the note to another location.</summary>
    public void SaveCopyTo(string destination)
    {
        if (File.Exists(destination)) File.Delete(destination);
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "VACUUM INTO $p";
            cmd.Parameters.AddWithValue("$p", destination);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Moves/renames the underlying file while the note is open.</summary>
    public void MoveTo(string newPath)
    {
        lock (_gate)
        {
            _conn.Close();
            _conn.Dispose();
            try { File.Move(Path, newPath); Path = newPath; }
            finally { _conn = Connect(Path); }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            try { Exec(_conn, "PRAGMA optimize;"); } catch { }
            _conn.Dispose();
        }
    }

    // ---- Helpers -----------------------------------------------------------------------------

    private static Dictionary<string, string> ReadMeta(SqliteConnection c)
    {
        var d = new Dictionary<string, string>();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT key, value FROM meta";
        using var r = cmd.ExecuteReader();
        while (r.Read()) d[r.GetString(0)] = r.GetString(1);
        return d;
    }

    private static T? TryJson<T>(string? json, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
    {
        if (string.IsNullOrEmpty(json)) return default;
        try { return JsonSerializer.Deserialize(json, info); } catch (JsonException) { return default; }
    }

    private static DateTime ParseDate(string? s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d)
            ? (d.Kind == DateTimeKind.Local ? d.ToUniversalTime() : DateTime.SpecifyKind(d, DateTimeKind.Utc)) : DateTime.UtcNow;

    private static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}
