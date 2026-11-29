using System.Diagnostics;
using System.Numerics;
using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Input;
using NativeWrite.Core.Layout;
using NativeWrite.Core.Serialization;
using NativeWrite.Export;
using NativeWrite.Storage;

// Engine micro-benchmarks for the CPU-side hot paths. GPU rendering, pen latency and startup
// must be measured on device (see docs/PERFORMANCE.md); these numbers bound the CPU budget.
// Usage: dotnet run -c Release --project bench/NativeWrite.Benchmarks

var rng = new Random(42);

Stroke Handwriting(int points, ToolKind tool = ToolKind.Ballpoint)
{
    var pts = new InkPoint[points];
    float x = rng.Next(10, 150), y = rng.Next(20, 270);
    for (int i = 0; i < points; i++)
    {
        float t = i * 0.12f;
        x += 0.35f + MathF.Sin(t * 1.7f) * 0.6f;
        y += MathF.Cos(t * 2.3f) * 0.8f;
        pts[i] = new InkPoint(x, y, 0.35f + 0.4f * MathF.Abs(MathF.Sin(t)), 10, -5, (uint)(i * 4));
    }
    return new Stroke(new StrokeStyle(tool, ArgbColor.Black, 0.5f, 1f), pts, true);
}

void Bench(string name, int iterations, Action body, string unit = "op")
{
    for (int i = 0; i < Math.Min(iterations, 20); i++) body(); // warm-up / tiering
    var sw = Stopwatch.StartNew();
    for (int i = 0; i < iterations; i++) body();
    sw.Stop();
    double us = sw.Elapsed.TotalMilliseconds * 1000 / iterations;
    Console.WriteLine($"{name,-58} {us,10:0.0} µs/{unit}");
}

Console.WriteLine($"NativeWrite engine benchmarks — {Environment.ProcessorCount} cores, {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}, .NET {Environment.Version}");
Console.WriteLine(new string('-', 80));

// 1. Live ink: outline rebuilt for the whole in-progress stroke on every pointer frame.
var s60 = Handwriting(60); var s250 = Handwriting(250); var s1000 = Handwriting(1000);
Bench("Live outline (no simplify): 1000 samples", 1000, () => StrokeGeometryBuilder.Build(s1000.Points, s1000.Style, true, simplify: false));
Console.WriteLine($"  vertices for 1000-sample stroke: live {StrokeGeometryBuilder.Build(s1000.Points, s1000.Style, true, false).Polygon.Length}, committed {StrokeGeometryBuilder.Build(s1000.Points, s1000.Style, true).Polygon.Length}");
Bench("Outline: typical word stroke (60 samples)", 20000, () => StrokeGeometryBuilder.Build(s60.Points, s60.Style, true));
Bench("Outline: long stroke (250 samples, ~1 s of 240 Hz pen)", 5000, () => StrokeGeometryBuilder.Build(s250.Points, s250.Style, true));
Bench("Outline: very long stroke (1000 samples)", 1000, () => StrokeGeometryBuilder.Build(s1000.Points, s1000.Style, true));
var hl = Handwriting(250, ToolKind.Highlighter);
Bench("Outline: highlighter (250 samples)", 5000, () => StrokeGeometryBuilder.Build(hl.Points, hl.Style, false));

// 2. Input routing per event.
var sink = new NullSink();
var router = new InputRouter(sink, InputSettings.Tablet);
ulong ts = 1;
var samples = new[] { new PointerSample(new Vector2(100, 100), 0.5f, 0, 0, 0) };
router.Process(new PointerInputEvent { PointerId = 1, Kind = PointerKind.Pen, Action = PointerAction.Down, Samples = samples });
Bench("Input router: pen move event", 200000, () =>
    router.Process(new PointerInputEvent { PointerId = 1, Kind = PointerKind.Pen, Action = PointerAction.Move, Samples = new[] { new PointerSample(new Vector2(100, 100), 0.5f, 0, 0, ts++) } }));

// 3. A dense page: 1500 strokes (a full page of handwriting).
var page = Enumerable.Range(0, 1500).Select(_ => Handwriting(rng.Next(20, 90))).ToList();
Bench("Area erase hit test against a full page (1500 strokes)", 500, () =>
{
    var c = new Vector2(100, 150);
    foreach (var s in page) InkHitTesting.EraseArea(s, c, 3f);
});
Bench("Stroke erase hit test against a full page", 500, () =>
{
    var c = new Vector2(100, 150);
    foreach (var s in page) InkHitTesting.HitsStroke(s, c, 1f);
});
var lasso = new[] { new Vector2(20, 20), new Vector2(180, 30), new Vector2(170, 200), new Vector2(30, 180) };
var lb = RectF.FromPoints(lasso);
Bench("Lasso selection over a full page", 200, () => { foreach (var s in page) InkHitTesting.IsInLasso(s, lasso, lb); });

// 4. Serialisation of a full page.
byte[] blob = PageCodec.Encode(page, Array.Empty<ImageObject>());
Bench("Encode full page (1500 strokes)", 200, () => PageCodec.Encode(page, Array.Empty<ImageObject>()));
Bench("Decode full page", 200, () => PageCodec.Decode(blob));
Console.WriteLine($"  full page size: {blob.Length / 1024.0:0.0} KB for {page.Sum(s => s.PointCount)} samples ({blob.Length / (double)page.Sum(s => s.PointCount):0.0} B/sample)");

// 5. Layout for a 500-page notebook.
var layout = new PageLayout();
var sizes = Enumerable.Repeat(SizeMm.A4Portrait, 500).ToList();
Bench("Layout 500 pages", 2000, () => layout.Update(sizes, ScrollDirection.Vertical));
Bench("Visible-page query (500 pages)", 200000, () => layout.VisibleRange(new RectF(0, rng.Next(0, 150000), 210, 400)));

// 6. Storage: incremental autosave of one changed page in a 200-page note.
var dir = Path.Combine(Path.GetTempPath(), "nwbench-" + Guid.NewGuid().ToString("N"));
var lib = new NoteLibrary(dir);
using (var file = lib.CreateNote(null, "bench", PageSettings.Default, out var doc))
{
    var undo = new UndoManager(doc);
    var sw = Stopwatch.StartNew();
    for (int i = 1; i < 200; i++) undo.Execute(new InsertPageCommand(i, doc.CreateBlankPage()));
    foreach (var p in doc.Pages.Take(50))
        undo.Execute(new ReplaceContentCommand("ink", p, addStrokes: page.Take(400).Select(s => s.CloneWithNewId(Vector2.Zero)).ToList()));
    file.Save(doc.TakeSnapshot());
    Console.WriteLine($"{"Initial save: 200 pages, 50 with 400 strokes",-58} {sw.ElapsedMilliseconds,10} ms");

    var target = doc.Pages[10];
    Bench("Autosave after one new stroke (200-page note)", 50, () =>
    {
        undo.Execute(new ReplaceContentCommand("ink", target, addStrokes: new[] { Handwriting(60) }));
        file.Save(doc.TakeSnapshot());
    }, "save");
    Bench("Snapshot on UI thread (200 pages)", 2000, () => doc.TakeSnapshot());
}
var path = Directory.GetFiles(dir)[0];
var swOpen = Stopwatch.StartNew();
using (var f = NoteFile.Open(path)) f.Load();
Console.WriteLine($"{"Open + load 200-page note (20,000 strokes)",-58} {swOpen.ElapsedMilliseconds,10} ms   ({new FileInfo(path).Length / 1024 / 1024.0:0.0} MB file)");

// 7. PDF export of the same note.
using (var f = NoteFile.Open(path))
{
    var d = f.Load();
    var swPdf = Stopwatch.StartNew();
    using var ms = new MemoryStream();
    new PdfExporter(_ => null, null).Export(d.TakeSnapshot(true), ms);
    Console.WriteLine($"{"PDF export, 200 pages (vector ink)",-58} {swPdf.ElapsedMilliseconds,10} ms   ({ms.Length / 1024 / 1024.0:0.0} MB)");
}
Directory.Delete(dir, true);

sealed class NullSink : IInputSink
{
    public void InkBegin(uint id, PointerKind k, InkIntent i, PointerSample s) { }
    public void InkContinue(uint id, ReadOnlySpan<PointerSample> s) { }
    public void InkEnd(uint id, bool d) { }
    public void GestureStarted() { }
    public void Pan(Vector2 d) { }
    public void Manipulate(Vector2 a, Vector2 b, float s) { }
    public void GestureEnded(Vector2 v) { }
    public void Tap(Vector2 p, PointerKind k) { }
    public void ContextRequested(Vector2 p) { }
    public void Hover(Vector2? p, bool e) { }
    public void ZoomAt(Vector2 f, float x) { }
}
