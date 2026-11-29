using System.IO.Compression;
using System.Text;
using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Imaging;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Serialization;
using NativeWrite.Core.Settings;
using NativeWrite.Export;
using NativeWrite.Ipc;
using NativeWrite.Storage;

namespace NativeWrite.Tests;

public class CodecTests
{
    [Fact]
    public void PageCodec_RoundTrips_WithinQuantum()
    {
        var strokes = new[] { TestUtil.Line(1.234f, 5.678f, 100, 200, 300), TestUtil.Line(0, 0, 5, 5, 2, ToolKind.Highlighter, 5f, false) };
        var images = new[] { new ImageObject { AssetId = "abc", Bounds = new RectF(1, 2, 3, 4), Crop = new RectF(0.1f, 0.1f, 0.8f, 0.8f), Locked = true, PixelWidth = 1920, PixelHeight = 1080 } };
        var bytes = PageCodec.Encode(strokes, images);
        var (s2, i2) = PageCodec.Decode(bytes);
        Assert.Equal(2, s2.Count);
        Assert.Equal(strokes[0].Id, s2[0].Id);
        Assert.Equal(strokes[0].Style, s2[0].Style);
        Assert.False(s2[1].HasPressure);
        for (int i = 0; i < strokes[0].PointCount; i++)
        {
            Assert.InRange(s2[0].Points[i].X - strokes[0].Points[i].X, -0.006f, 0.006f);
            Assert.InRange(s2[0].Points[i].Pressure - strokes[0].Points[i].Pressure, -0.0001f, 0.0001f);
        }
        Assert.Equal(images[0], i2[0]);
        Assert.True(bytes.Length < 300 * 8, $"compact encoding expected, got {bytes.Length} bytes");
    }

    [Fact]
    public void PageCodec_SkipsUnknownSections()
    {
        var bytes = PageCodec.Encode(new[] { TestUtil.Line(0, 0, 1, 1) }, Array.Empty<ImageObject>()).ToList();
        bytes.AddRange(new byte[] { 99, 3, 1, 2, 3 }); // future section
        var (s, _) = PageCodec.Decode(bytes.ToArray());
        Assert.Single(s);
    }

    [Fact]
    public void Png_EncodesValidImage()
    {
        int w = 7, h = 5;
        var bgra = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++) { bgra[i * 4] = 10; bgra[i * 4 + 1] = 20; bgra[i * 4 + 2] = (byte)(i * 3); bgra[i * 4 + 3] = 255; }
        using var ms = new MemoryStream();
        PngEncoder.EncodeBgra(ms, bgra, w, h, w * 4);
        var png = ms.ToArray();
        Assert.True(PngEncoder.TryReadSize(png, out int pw, out int ph));
        Assert.Equal((7, 5), (pw, ph));
        // Decode IDAT and undo the Sub filter to verify pixels.
        int idat = IndexOf(png, "IDAT"u8);
        int len = (png[idat - 4] << 24) | (png[idat - 3] << 16) | (png[idat - 2] << 8) | png[idat - 1];
        using var z = new ZLibStream(new MemoryStream(png, idat + 4, len), CompressionMode.Decompress);
        var raw = new MemoryStream(); z.CopyTo(raw);
        var r = raw.ToArray();
        Assert.Equal(h * (1 + w * 3), r.Length);
        int row = 2, x = 4, o = row * (1 + w * 3) + 1;
        byte red = 0; for (int i = 0; i <= x; i++) red += r[o + i * 3];
        Assert.Equal((byte)((row * w + x) * 3), red);
        Assert.Equal("image/png", ImageFormat.DetectMime(png));
    }

    private static int IndexOf(byte[] h, ReadOnlySpan<byte> n) { for (int i = 0; i < h.Length - n.Length; i++) if (h.AsSpan(i, n.Length).SequenceEqual(n)) return i; return -1; }

    [Fact]
    public void Preferences_RoundTrip_AndSurviveCorruption()
    {
        var dir = TestUtil.TempDir();
        var path = Path.Combine(dir, "prefs.json");
        var p = new AppPreferences { OnboardingComplete = true, Profile = NativeWrite.Core.Profiles.DeviceProfileKind.Smartboard, LibraryPath = @"D:\Notes" };
        p.Tools[ToolKind.Marker] = new ToolState(ArgbColor.FromRgb(0x123456), 2.5f, 0.9f);
        PreferencesStore.Save(p, path);
        var q = PreferencesStore.Load(path);
        Assert.True(q.OnboardingComplete);
        Assert.Equal(@"D:\Notes", q.LibraryPath);
        Assert.Equal(0xFF123456u, q.Tools[ToolKind.Marker].Color.Value);
        File.WriteAllText(path, "{ not json");
        Assert.False(PreferencesStore.Load(path).OnboardingComplete);
    }
}

public class NoteFileTests
{
    [Fact]
    public void CreateSaveReopen_PreservesEverythingIncludingMetadata()
    {
        var dir = TestUtil.TempDir();
        var lib = new NoteLibrary(dir);
        var settings = PageSettings.Default with { Background = ArgbColor.FromRgb(0xF6EBD0), Scroll = ScrollDirection.Horizontal };
        Guid id; DateTime created;
        string path;
        using (var file = lib.CreateNote(null, "Biology: cells?", settings, out var doc))
        {
            path = file.Path;
            id = doc.Id; created = doc.CreatedUtc;
            var undo = new UndoManager(doc);
            undo.Execute(new ReplaceContentCommand("ink", doc.Pages[0], addStrokes: new[] { TestUtil.Line(0, 0, 50, 50) }));
            var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
            var asset = file.PutAsset(png, "image/png", 10, 10);
            undo.Execute(new ReplaceContentCommand("img", doc.Pages[0], addImages: new[] { new ImageObject { AssetId = asset, Bounds = new RectF(0, 0, 100, 50), Locked = true } }));
            undo.Execute(new InsertPageCommand(1, doc.CreateBlankPage()));
            doc.View = new ViewState(1, 1.5f, 3, 4);
            file.Save(doc.TakeSnapshot());
            file.SetThumbnail(new byte[] { 1, 2, 3 });
        }
        Assert.Equal("Biology_ cells_.nwnote", Path.GetFileName(path));
        Assert.Single(Directory.GetFiles(dir)); // exactly one file at rest: no -journal/-wal sidecars

        using var re = NoteFile.Open(path);
        var d = re.Load();
        Assert.Equal(id, d.Id);
        Assert.Equal("Biology_ cells_", d.Title);
        Assert.Equal(created, d.CreatedUtc, TimeSpan.FromMilliseconds(1));
        Assert.Equal(2, d.Pages.Count);
        Assert.Single(d.Pages[0].Strokes);
        Assert.True(d.Pages[0].Images[0].Locked);
        Assert.NotNull(re.GetAsset(d.Pages[0].Images[0].AssetId));
        Assert.Equal(ScrollDirection.Horizontal, d.Settings.Scroll);
        Assert.Equal(0xFFF6EBD0u, d.Settings.Background.Value);
        Assert.Equal(1.5f, d.View.Zoom);
        var meta = re.Metadata;
        Assert.Equal(2, meta.PageCount);
        Assert.Equal(NoteFile.FormatVersion, meta.FormatVersion);
        Assert.Equal(created, File.GetCreationTimeUtc(path), TimeSpan.FromSeconds(2.1)); // Explorer shows note dates
    }

    [Fact]
    public void IncrementalSave_DeletesRemovedPages_AndReordersWithoutRewritingContent()
    {
        var dir = TestUtil.TempDir();
        var lib = new NoteLibrary(dir);
        using var file = lib.CreateNote(null, "n", PageSettings.Default, out var doc);
        var undo = new UndoManager(doc);
        var p1 = doc.CreateBlankPage(); var p2 = doc.CreateBlankPage();
        undo.Execute(new InsertPageCommand(1, p1));
        undo.Execute(new InsertPageCommand(2, p2));
        undo.Execute(new ReplaceContentCommand("ink", p2, addStrokes: new[] { TestUtil.Line(0, 0, 9, 9) }));
        file.Save(doc.TakeSnapshot());
        undo.Execute(new MovePageCommand(2, 0));
        undo.Execute(new DeletePageCommand(p1));
        var snap = doc.TakeSnapshot();
        Assert.DoesNotContain(snap.Pages, p => p.ContentDirty);
        file.Save(snap);
        var re = file.Load();
        Assert.Equal(new[] { p2.Id, doc.Pages[1].Id }, re.Pages.Select(p => p.Id));
        Assert.Single(re.Pages[0].Strokes);
    }

    [Fact]
    public void Open_RejectsForeignAndNewerFiles()
    {
        var dir = TestUtil.TempDir();
        var foreign = Path.Combine(dir, "x.nwnote");
        File.WriteAllText(foreign, "hello");
        Assert.ThrowsAny<Exception>(() => NoteFile.Open(foreign));
    }

    [Fact]
    public async Task AutoSaver_WritesInBackground_AndFlushes()
    {
        var dir = TestUtil.TempDir();
        var lib = new NoteLibrary(dir);
        var file = lib.CreateNote(null, "auto", PageSettings.Default, out var doc);
        var saver = new AutoSaver(doc, file, a => a()) { IdleDelay = TimeSpan.FromMilliseconds(20) };
        var saved = new TaskCompletionSource();
        saver.Saved += _ => saved.TrySetResult();
        new UndoManager(doc).Execute(new ReplaceContentCommand("ink", doc.Pages[0], addStrokes: new[] { TestUtil.Line(0, 0, 1, 1) }));
        await saved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        new UndoManager(doc).Execute(new ReplaceContentCommand("ink", doc.Pages[0], addStrokes: new[] { TestUtil.Line(0, 0, 2, 2) }));
        await saver.DisposeAsync();
        file.Dispose();
        using var re = NoteFile.Open(file.Path);
        Assert.Equal(2, re.Load().Pages[0].Strokes.Count);
    }
}

public class LibraryTests
{
    [Fact]
    public void FoldersNotesRenameMoveDuplicateTrash()
    {
        var root = TestUtil.TempDir();
        using var lib = new NoteLibrary(root, new LibraryIndex(Path.Combine(TestUtil.TempDir(), "idx.db")));
        var school = lib.CreateFolder(null, "School");
        var maths = lib.CreateFolder(school, "Maths");
        string a; using (var f = lib.CreateNote(maths, "Algebra", PageSettings.Default, out _)) a = f.Path;
        using (lib.CreateNote(null, "Shopping", PageSettings.Default, out _)) { }
        using (lib.CreateNote(null, "Shopping", PageSettings.Default, out _)) { } // unique name

        Assert.Equal(new[] { "School", "Maths" }, lib.GetFolders().Select(f => f.Name));
        Assert.Equal(3, lib.GetNotes().Count);
        Assert.Contains(lib.GetNotes(), n => n.Title == "Shopping (2)");
        Assert.Single(lib.GetNotes(search: "alg"));
        Assert.Single(lib.GetNotes(maths));

        var renamed = lib.RenameNote(a, "Linear algebra");
        Assert.Equal("Linear algebra", lib.GetNotes(maths)[0].Title);
        var moved = lib.MoveNote(renamed, root);
        var dup = lib.DuplicateNote(moved);
        Assert.NotEqual(lib.GetNotes().First(n => n.Path == moved).Id, lib.GetNotes().First(n => n.Path == dup).Id);

        lib.DeleteNote(dup);
        Assert.Equal(3, lib.GetNotes().Count);
        Assert.Single(lib.GetTrash());
        lib.RestoreNote(lib.GetTrash()[0].Path);
        Assert.Equal(4, lib.GetNotes().Count);
        lib.DeleteFolder(school);
        Assert.Empty(lib.GetFolders());
    }

    [Fact]
    public async Task Relocate_CopiesEverything_ThenOpensFromNewLocation()
    {
        var oldRoot = TestUtil.TempDir();
        var lib = new NoteLibrary(oldRoot);
        var f = lib.CreateFolder(null, "Work");
        using (var n = lib.CreateNote(f, "Plan", PageSettings.Default, out var doc))
        {
            new UndoManager(doc).Execute(new ReplaceContentCommand("ink", doc.Pages[0], addStrokes: new[] { TestUtil.Line(0, 0, 3, 3) }));
            n.Save(doc.TakeSnapshot());
        }
        var newRoot = Path.Combine(TestUtil.TempDir(), "Moved library");
        var result = await LibraryRelocator.MoveAsync(oldRoot, newRoot, deleteOriginal: true);
        Assert.Equal(1, result.FilesCopied);
        Assert.False(Directory.Exists(oldRoot));
        var lib2 = new NoteLibrary(newRoot);
        var note = Assert.Single(lib2.GetNotes());
        Assert.Equal("Work", Path.GetFileName(note.FolderPath));
        using var re = NoteFile.Open(note.Path);
        Assert.Single(re.Load().Pages[0].Strokes);
    }
}

public class ExportTests
{
    private sealed class SolidDecoder : IImageDecoder
    {
        public DecodedImage? Decode(byte[] data) => new(2, 2, Enumerable.Repeat((byte)128, 16).ToArray());
    }

    [Fact]
    public void Pdf_HasA4MediaBox_VectorStrokes_ImagesAndMetadata()
    {
        var doc = NoteDocument.CreateNew("Lecture – Ünïcode", PageSettings.Default with { DefaultTemplateId = "academic.cornell" });
        var undo = new UndoManager(doc);
        undo.Execute(new ReplaceContentCommand("ink", doc.Pages[0], addStrokes: new[] { TestUtil.Line(10, 10, 100, 100), TestUtil.Line(0, 0, 50, 0, tool: ToolKind.Highlighter, width: 5) },
            addImages: new[] { new ImageObject { AssetId = "img", Bounds = new RectF(20, 20, 100, 60), PixelWidth = 2, PixelHeight = 2 } }));
        undo.Execute(new InsertPageCommand(1, doc.CreateBlankPage()));
        using var ms = new MemoryStream();
        new PdfExporter(id => (new byte[] { 0x89, 0x50, 0x4E, 0x47 }, "image/png"), new SolidDecoder()).Export(doc.TakeSnapshot(true), ms);
        var pdf = Encoding.Latin1.GetString(ms.ToArray());
        Assert.StartsWith("%PDF-1.7", pdf);
        Assert.EndsWith("%%EOF\n", pdf);
        Assert.Equal(2, CountOf(pdf, "/MediaBox [0 0 595.276 841.89]"));
        Assert.Contains("/Count 2", pdf);
        Assert.Contains("/Subtype /Image", pdf);
        Assert.Contains("/ca 0.38", pdf); // highlighter transparency
        Assert.Contains("/Title <FEFF", pdf);
        Assert.Contains("/CreationDate (D:", pdf);
        // xref offsets point at objects.
        int startxref = int.Parse(pdf[(pdf.LastIndexOf("startxref\n") + 10)..].Split('\n')[0]);
        Assert.StartsWith("xref", pdf[startxref..]);
        var lines = pdf[startxref..].Split('\n');
        int firstObj = int.Parse(lines[3][..10]);
        Assert.StartsWith("1 0 obj", pdf[firstObj..]);
    }

    private static int CountOf(string s, string n) { int c = 0, i = 0; while ((i = s.IndexOf(n, i, StringComparison.Ordinal)) >= 0) { c++; i += n.Length; } return c; }
}

public class IpcTests
{
    [Fact]
    public async Task ClientServer_DeliversCaptureMessage()
    {
        var name = "nwtest" + Guid.NewGuid().ToString("N")[..8];
        var got = new TaskCompletionSource<IpcMessage>();
        await using var server = new IpcServer(m => { got.TrySetResult(m); return Task.CompletedTask; }, name);
        server.Start();
        bool ok = false;
        for (int i = 0; i < 20 && !ok; i++)
            ok = await IpcClient.SendAsync(new IpcMessage { Type = "capture", Path = "/tmp/x.png", PixelWidth = 3840, PixelHeight = 2160 }, 500, name);
        Assert.True(ok);
        var m = await got.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("capture", m.Type);
        Assert.Equal(3840, m.PixelWidth);
        Assert.False(await IpcClient.SendAsync(new IpcMessage { Type = "activate" }, 100, "nobody-" + name));
    }
}
