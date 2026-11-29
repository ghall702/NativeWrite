using System.Numerics;
using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Templates;
using NativeWrite.Export;

// Renders README showcase material with NativeWrite's real engine: synthetic handwriting
// (Hershey single-stroke cursive font, pressure-varying) → StrokeGeometryBuilder → templates →
// PdfExporter. Rasterise the PDFs with pdftoppm (see tools/render-showcase.sh).
// Usage: NativeWrite.Showcase <hershey-font.jhf> <output-dir>

var font = HersheyFont.Load(args[0]);
var outDir = args[1];
Directory.CreateDirectory(outDir);
var rng = new Random(7);
var exporter = new PdfExporter(_ => null, null);

ArgbColor C(uint rgb) => ArgbColor.FromRgb(rgb);
var ink = C(0x1A1A1A); var blue = C(0x1B3A8C); var red = C(0xD62F3A); var green = C(0x1E8C4E); var purple = C(0x7A3EA8);

void Save(string name, NoteDocument doc)
{
    using var fs = File.Create(Path.Combine(outDir, name + ".pdf"));
    exporter.Export(doc.TakeSnapshot(true), fs);
}

NoteDocument NewDoc(string title, SizeMm size, string template, ArgbColor paper)
{
    var d = NoteDocument.CreateNew(title, PageSettings.Default with { Background = paper, DefaultTemplateId = template });
    var u = new UndoManager(d);
    u.Execute(new ResizePageCommand(d.Pages[0], size));
    return d;
}

void Add(NoteDocument d, int page, IEnumerable<Stroke> strokes) =>
    new UndoManager(d).Execute(new ReplaceContentCommand("ink", d.Pages[page], addStrokes: strokes.ToList()));

IEnumerable<Stroke> Write(string text, float x, float baseline, float height, ToolKind tool, ArgbColor color, float width, float slant = 0.18f)
    => font.Layout(text, x, baseline, height, slant, rng).Select(path => MakeStroke(path, tool, color, width));

Stroke MakeStroke(List<Vector2> path, ToolKind tool, ArgbColor color, float width)
{
    var pts = new InkPoint[path.Count];
    float phase = (float)rng.NextDouble() * 6f;
    for (int i = 0; i < path.Count; i++)
    {
        float t = path.Count == 1 ? 0.5f : i / (float)(path.Count - 1);
        // Natural pressure: ramps up, wanders, eases off at the end.
        float p = 0.35f + 0.45f * MathF.Sin(MathF.PI * MathF.Min(1, t * 1.15f)) + 0.12f * MathF.Sin(phase + i * 0.7f);
        pts[i] = new InkPoint(path[i].X, path[i].Y, Math.Clamp(p, 0.1f, 1f), 0, 0, (uint)(i * 4));
    }
    return new Stroke(new StrokeStyle(tool, color, width, ToolBehavior.DefaultOpacity(tool)), pts, tool is not (ToolKind.Marker or ToolKind.Highlighter));
}

Stroke Line(IEnumerable<Vector2> pts, ToolKind tool, ArgbColor color, float width, float jitter = 0.15f)
{
    var list = pts.Select(p => p + new Vector2((float)(rng.NextDouble() - 0.5) * jitter, (float)(rng.NextDouble() - 0.5) * jitter)).ToList();
    return MakeStroke(list, tool, color, width);
}

IEnumerable<Vector2> Seg(Vector2 a, Vector2 b, int n = 16) => Enumerable.Range(0, n).Select(i => Vector2.Lerp(a, b, i / (float)(n - 1)));

IEnumerable<Vector2> Ellipse(Vector2 c, float rx, float ry, float start = -0.3f, float sweep = 6.9f, int n = 60) =>
    Enumerable.Range(0, n).Select(i => { float a = start + sweep * i / (n - 1); float k = 1 + 0.04f * MathF.Sin(a * 3); return c + new Vector2(MathF.Cos(a) * rx * k, MathF.Sin(a) * ry * k); });

// ---- 1. Hero: lecture notes on a lined page ------------------------------------------------------
{
    var d = NewDoc("Biology", SizeMm.A4Portrait, "academic.margins", C(0xFFFFFF));
    var s = new List<Stroke>();
    s.AddRange(Write("Photosynthesis", 34, 34, 9, ToolKind.Fountain, blue, 0.9f));
    s.Add(Line(Seg(new(33, 37.5f), new(122, 36.8f), 30), ToolKind.Marker, red, 0.8f));
    s.Add(Line(Seg(new(33, 74.4f), new(83, 74.2f), 20), ToolKind.Highlighter, C(0xFFE14D), 5.5f, 0.05f));
    s.Add(Line(Seg(new(114, 74.4f), new(170, 74.0f), 20), ToolKind.Highlighter, C(0x8BE38F), 5.5f, 0.05f));
    float y = 52;
    foreach (var (txt, col) in new[] {
        ("Plants turn light into chemical energy", ink),
        ("in the chloroplasts of their leaves.", ink),
        ("6CO2 + 6H2O  ->  C6H12O6 + 6O2", blue),
        ("Light reactions happen in the thylakoids", ink),
        ("and make ATP and NADPH for the cycle.", ink) })
    {
        s.AddRange(Write(txt, 34, y, 5.2f, ToolKind.Ballpoint, col, 0.45f));
        y += 8;
    }
    // Diagram: leaf cell with chloroplast, arrows and labels.
    s.Add(Line(Ellipse(new(72, 132), 34, 20), ToolKind.Pencil, C(0x3C3C3C), 0.6f));
    s.Add(Line(Ellipse(new(70, 133), 13, 7, 0, 6.6f), ToolKind.Ballpoint, green, 0.6f));
    for (int i = 0; i < 4; i++) s.Add(Line(Seg(new(61 + i * 5, 130), new(61 + i * 5, 136), 6), ToolKind.Ballpoint, green, 0.45f));
    s.Add(Line(Seg(new(118, 112), new(98, 124), 14), ToolKind.Ballpoint, red, 0.5f));
    s.Add(Line(Seg(new(98, 124), new(103, 124.5f), 4), ToolKind.Ballpoint, red, 0.5f));
    s.Add(Line(Seg(new(98, 124), new(100, 119.5f), 4), ToolKind.Ballpoint, red, 0.5f));
    s.AddRange(Write("sunlight", 120, 112, 4.6f, ToolKind.Ballpoint, red, 0.42f));
    s.AddRange(Write("chloroplast", 92, 152, 4.4f, ToolKind.Ballpoint, green, 0.42f));
    s.Add(Line(Seg(new(90, 149), new(78, 138), 12), ToolKind.Ballpoint, green, 0.45f));
    // Summary box.
    var box = new List<Vector2> { new(34, 172), new(176, 172), new(176, 196), new(34, 196), new(34, 172.3f) };
    s.Add(Line(Densify(box), ToolKind.Marker, purple, 0.7f));
    s.AddRange(Write("Key idea: light energy is stored as sugar.", 40, 186, 5.2f, ToolKind.Ballpoint, purple, 0.45f));
    Add(d, 0, s);
    Save("hero", d);

    static IEnumerable<Vector2> Densify(List<Vector2> pts)
    {
        for (int i = 0; i < pts.Count - 1; i++)
            for (int k = 0; k < 20; k++) yield return Vector2.Lerp(pts[i], pts[i + 1], k / 20f);
        yield return pts[^1];
    }
}

// ---- 2. Pens: each tool with the same pressure wave ---------------------------------------------
{
    var d = NewDoc("Pens", new SizeMm(190, 118), TemplateIds.Blank, C(0xFFFFFF));
    var s = new List<Stroke>();
    var tools = new (ToolKind Tool, string Name, ArgbColor Color, float Width)[]
    {
        (ToolKind.Ballpoint, "Ballpoint", ink, 0.9f), (ToolKind.Fountain, "Fountain pen", blue, 1.7f),
        (ToolKind.Pencil, "Pencil", C(0x444444), 1.0f), (ToolKind.Marker, "Marker", red, 2.4f), (ToolKind.Highlighter, "Highlighter", C(0xFFC800), 6f),
    };
    for (int r = 0; r < tools.Length; r++)
    {
        var (tool, name, color, width) = tools[r];
        float y0 = 16 + r * 21;
        s.AddRange(Write(name, 10, y0 + 2, 4.6f, ToolKind.Ballpoint, C(0x6B7280), 0.35f, 0.1f));
        var wave = tool == ToolKind.Highlighter
            // Loops cross the stroke over itself: it is filled once, so no darker overlaps.
            ? Enumerable.Range(0, 90).Select(i => { float t = i / 89f; float a = t * MathF.PI * 6; return new Vector2(70 + t * 96 + MathF.Sin(a) * 12, y0 + 1 - MathF.Cos(a) * 6.5f); }).ToList()
            : Enumerable.Range(0, 90).Select(i => { float t = i / 89f; return new Vector2(62 + t * 118, y0 - MathF.Sin(t * MathF.PI * 3) * 4.5f); }).ToList();
        var pts = wave.Select((p, i) => new InkPoint(p.X, p.Y, 0.15f + 0.85f * MathF.Pow(MathF.Sin(MathF.PI * i / 89f), 1.2f), 0, 0, (uint)i)).ToArray();
        s.Add(new Stroke(new StrokeStyle(tool, color, width, ToolBehavior.DefaultOpacity(tool)), pts, tool is not (ToolKind.Marker or ToolKind.Highlighter)));
    }
    // Highlighter crossing itself: one fill, no dark overlap patches.
    Add(d, 0, s);
    Save("pens", d);
}

// ---- 3. Templates: every built-in template on its own page --------------------------------------
{
    var all = TemplateRegistry.All.ToList();
    var d = NoteDocument.CreateNew("Templates", PageSettings.Default);
    var u = new UndoManager(d);
    for (int i = 1; i < all.Count; i++) u.Execute(new InsertPageCommand(i, d.CreateBlankPage()));
    for (int i = 0; i < all.Count; i++) u.Execute(new SetTemplateCommand(d, new[] { d.Pages[i] }, all[i].Id, false));
    Save("templates", d);
    File.WriteAllLines(Path.Combine(outDir, "templates.txt"), all.Select(t => t.Name));
}

// ---- 4. Paper colours: the same note on different papers ----------------------------------------
foreach (var (name, paper, template, pen) in new[] {
    ("paper-white", C(0xFFFFFF), "basic.grid.small", ink), ("paper-cream", C(0xF6EBD0), "basic.lined", C(0x5A3A1E)),
    ("paper-blue", C(0xDDEBF5), "basic.dotted", blue), ("paper-black", C(0x1C1C1E), "basic.grid.small", C(0xF5F5F5)) })
{
    var d = NewDoc(name, new SizeMm(110, 78), template, paper);
    var s = new List<Stroke>();
    s.AddRange(Write("Monday", 10, 18, 7, ToolKind.Fountain, pen, 0.8f));
    s.AddRange(Write("Read chapter 4", 10, 34, 4.8f, ToolKind.Ballpoint, pen, 0.45f));
    s.AddRange(Write("Physics lab at 2pm", 10, 46, 4.8f, ToolKind.Ballpoint, pen, 0.45f));
    s.AddRange(Write("Call the dentist", 10, 58, 4.8f, ToolKind.Ballpoint, pen, 0.45f));
    s.Add(Line(Seg(new(9, 45), new(70, 44.2f), 20), ToolKind.Highlighter, name == "paper-black" ? C(0xFF6FAE) : C(0xFFE14D), 5f, 0.05f));
    s.Add(Line(Seg(new(9, 55.6f), new(62, 56.2f), 18), ToolKind.Marker, C(0xE5383B), 0.5f));
    Add(d, 0, s);
    Save(name, d);
}

// ---- 5. Smartboard / landscape: maths on a whiteboard-style landscape page ----------------------
{
    var d = NewDoc("Maths", new SizeMm(297, 167), "academic.math", C(0xFFFFFF));
    var s = new List<Stroke>();
    s.AddRange(Write("Solving quadratics", 16, 24, 9, ToolKind.Marker, blue, 1.4f));
    s.AddRange(Write("x^2 - 5x + 6 = 0", 18, 50, 8, ToolKind.Marker, ink, 1.1f));
    s.AddRange(Write("(x - 2)(x - 3) = 0", 18, 72, 8, ToolKind.Marker, ink, 1.1f));
    s.AddRange(Write("x = 2  or  x = 3", 18, 96, 8, ToolKind.Marker, red, 1.2f));
    s.Add(Line(Ellipse(new(72, 92), 60, 10, -0.2f, 6.6f), ToolKind.Marker, green, 1f));
    // Parabola sketch on axes.
    s.Add(Line(Seg(new(170, 140), new(280, 140), 30), ToolKind.Marker, ink, 0.9f));
    s.Add(Line(Seg(new(186, 150), new(186, 30), 30), ToolKind.Marker, ink, 0.9f));
    s.Add(Line(Enumerable.Range(0, 60).Select(i => { float x = 1.15f + i * 2.7f / 59f; float yv = (x - 2) * (x - 3); return new Vector2(186 + x * 22, 140 - yv * 30); }), ToolKind.Marker, purple, 1.2f));
    s.AddRange(Write("2", 228.5f, 151, 5, ToolKind.Marker, red, 0.8f));
    s.AddRange(Write("3", 250.5f, 151, 5, ToolKind.Marker, red, 0.8f));
    Add(d, 0, s);
    Save("smartboard", d);
}

Console.WriteLine($"Showcase PDFs written to {outDir}");

/// <summary>Parser + layout for Hershey .jhf single-stroke fonts.</summary>
sealed class HersheyFont
{
    private readonly Dictionary<char, (int Left, int Right, List<List<(int X, int Y)>> Strokes)> _glyphs = new();

    public static HersheyFont Load(string path)
    {
        var f = new HersheyFont();
        var text = File.ReadAllText(path).Replace("\r", "");
        var lines = text.Split('\n');
        var records = new List<string>();
        string? cur = null; int need = 0;
        foreach (var raw in lines)
        {
            if (cur is null)
            {
                if (raw.Length < 8 || raw.StartsWith('#')) continue;
                need = int.Parse(raw.Substring(5, 3).Trim()) * 2;
                cur = raw[8..];
            }
            else cur += raw;
            if (cur.Length >= need) { records.Add(cur[..need]); cur = null; }
        }
        char ch = ' ';
        foreach (var rec in records)
        {
            int left = rec[0] - 'R', right = rec[1] - 'R';
            var strokes = new List<List<(int, int)>> { new() };
            for (int i = 2; i + 1 < rec.Length; i += 2)
            {
                if (rec[i] == ' ' && rec[i + 1] == 'R') { strokes.Add(new()); continue; }
                strokes[^1].Add((rec[i] - 'R', rec[i + 1] - 'R'));
            }
            f._glyphs[ch++] = (left, right, strokes.Where(s => s.Count > 0).ToList());
        }
        return f;
    }

    /// <summary>Lays out text (mm). Adds per-glyph size/baseline wobble so it reads as handwriting.</summary>
    public IEnumerable<List<Vector2>> Layout(string text, float x, float baseline, float capHeightMm, float slant, Random rng)
    {
        float scale = capHeightMm / 21f; // Hershey cap height ≈ 21 units
        float wobble = 0;
        foreach (var c in text)
        {
            if (!_glyphs.TryGetValue(c, out var g)) g = _glyphs[' '];
            wobble = wobble * 0.6f + (float)(rng.NextDouble() - 0.5) * 0.5f;
            float s = scale * (1 + (float)(rng.NextDouble() - 0.5) * 0.06f);
            float ox = x - g.Left * s;
            foreach (var stroke in g.Strokes)
            {
                var pts = stroke.Select(p =>
                {
                    float px = ox + p.X * s, py = baseline + (p.Y - 9) * s + wobble * scale;
                    px -= (py - baseline) * slant;
                    return new Vector2(px, py);
                }).ToList();
                yield return pts;
            }
            x += (g.Right - g.Left) * s * 0.96f;
        }
    }
}
