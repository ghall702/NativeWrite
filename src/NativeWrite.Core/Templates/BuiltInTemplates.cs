using System.Numerics;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;

namespace NativeWrite.Core.Templates;

/// <summary>Procedural definitions of the built-in paper styles (all dimensions in millimetres).</summary>
internal static class BuiltInTemplates
{
    private const float Hair = 0.18f;
    private const float Thin = 0.25f;

    public static IEnumerable<TemplateDefinition> All()
    {
        // ---- Basic ---------------------------------------------------------------------------
        yield return T(TemplateIds.Blank, "Blank paper", TemplateCategory.Basic, (c, s, p) => { });
        yield return T(TemplateIds.Lined, "Lined", TemplateCategory.Basic, (c, s, p) => Lines(c, s, p, 8f, 24f));
        yield return T(TemplateIds.LinedNarrow, "Lined (narrow)", TemplateCategory.Basic, (c, s, p) => Lines(c, s, p, 6f, 20f));
        yield return T(TemplateIds.LinedWide, "Lined (wide)", TemplateCategory.Basic, (c, s, p) => Lines(c, s, p, 10f, 26f));
        yield return T(TemplateIds.GridSmall, "Small squares", TemplateCategory.Basic, (c, s, p) => Grid(c, s, p, 5f, 0));
        yield return T(TemplateIds.GridLarge, "Large squares", TemplateCategory.Basic, (c, s, p) => Grid(c, s, p, 10f, 0));
        yield return T(TemplateIds.Dotted, "Dotted", TemplateCategory.Basic, (c, s, p) => Dots(c, s, p, 5f, 0f));

        // ---- Academic ------------------------------------------------------------------------
        yield return T("academic.cornell", "Cornell notes", TemplateCategory.Academic, Cornell);
        yield return T("academic.handwriting", "Handwriting practice", TemplateCategory.Academic, Handwriting);
        yield return T("academic.math", "Mathematics grid", TemplateCategory.Academic, (c, s, p) => Grid(c, s, p, 5f, 5));
        yield return T("academic.music", "Music manuscript", TemplateCategory.Academic, Music);
        yield return T("academic.margins", "Lined with margins", TemplateCategory.Academic, (c, s, p) =>
        {
            Lines(c, s, p, 8f, 28f);
            c.Line(new(s.Width > s.Height ? 34 : 28, 0), new(s.Width > s.Height ? 34 : 28, s.Height), Thin, p.Accent);
            c.Line(new(0, 20), new(s.Width, 20), Thin, p.Accent);
        });

        // ---- Planners ------------------------------------------------------------------------
        yield return T("planner.daily", "Daily planner", TemplateCategory.Planners, Daily);
        yield return T("planner.weekly", "Weekly planner", TemplateCategory.Planners, Weekly);
        yield return T("planner.monthly", "Monthly planner", TemplateCategory.Planners, Monthly);
        yield return T("planner.todo", "To-do list", TemplateCategory.Planners, Todo);

        // ---- Journals ------------------------------------------------------------------------
        yield return T("journal.basic", "Basic journal", TemplateCategory.Journals, (c, s, p) => JournalHeader(c, s, p));
        yield return T("journal.lined", "Lined journal", TemplateCategory.Journals, (c, s, p) =>
        {
            JournalHeader(c, s, p);
            Lines(c, s, p, 7f, 40f, margin: 16f);
        });
        yield return T("journal.dotted", "Dotted journal", TemplateCategory.Journals, (c, s, p) =>
        {
            JournalHeader(c, s, p);
            Dots(c, s, p, 5f, 38f);
        });

        // ---- Covers --------------------------------------------------------------------------
        yield return Cover("cover.navy", "Navy cover", 0xFF22335A, 0xFFE9C46A);
        yield return Cover("cover.coral", "Coral cover", 0xFFE76F51, 0xFFFFF1E6);
        yield return Cover("cover.sage", "Sage cover", 0xFF87A878, 0xFFF4F1DE);
        yield return Cover("cover.charcoal", "Charcoal cover", 0xFF2B2D31, 0xFFB8C0CC);
    }

    private static TemplateDefinition T(string id, string name, TemplateCategory cat, Action<ITemplateCanvas, SizeMm, TemplatePalette> draw)
        => new() { Id = id, Name = name, Category = cat, Draw = draw };

    private static TemplateDefinition Cover(string id, string name, uint color, uint accent) => new()
    {
        Id = id, Name = name, Category = TemplateCategory.Covers,
        Draw = (c, s, p) =>
        {
            c.FillRect(new RectF(0, 0, s.Width, s.Height), new ArgbColor(color));
            c.FillRect(new RectF(0, 0, 14, s.Height), Darken(new ArgbColor(color)));
            float bandY = s.Height * 0.28f;
            c.FillRect(new RectF(s.Width * 0.18f, bandY, s.Width * 0.64f, 34), new ArgbColor(accent).WithAlpha(0xF0));
            c.StrokeRect(new RectF(s.Width * 0.18f + 3, bandY + 3, s.Width * 0.64f - 6, 28), 0.35f, new ArgbColor(color).WithAlpha(0x90));
        },
    };

    private static ArgbColor Darken(ArgbColor c) =>
        ArgbColor.FromArgb(c.A, (byte)(c.R * 0.78f), (byte)(c.G * 0.78f), (byte)(c.B * 0.78f));

    // ---- Primitives --------------------------------------------------------------------------

    private static void Lines(ITemplateCanvas c, SizeMm s, TemplatePalette p, float spacing, float top, float margin = 0)
    {
        for (float y = top; y < s.Height - 8; y += spacing)
            c.Line(new(margin, y), new(s.Width - margin, y), Hair, p.Line);
    }

    private static void Grid(ITemplateCanvas c, SizeMm s, TemplatePalette p, float spacing, int majorEvery)
    {
        int nx = (int)(s.Width / spacing), ny = (int)(s.Height / spacing);
        float ox = (s.Width - nx * spacing) / 2, oy = (s.Height - ny * spacing) / 2;
        for (int i = 0; i <= nx; i++)
        {
            bool major = majorEvery > 0 && i % majorEvery == 0;
            float x = ox + i * spacing;
            c.Line(new(x, oy), new(x, oy + ny * spacing), major ? Thin : Hair, major ? p.StrongLine : p.Line);
        }
        for (int j = 0; j <= ny; j++)
        {
            bool major = majorEvery > 0 && j % majorEvery == 0;
            float y = oy + j * spacing;
            c.Line(new(ox, y), new(ox + nx * spacing, y), major ? Thin : Hair, major ? p.StrongLine : p.Line);
        }
    }

    private static void Dots(ITemplateCanvas c, SizeMm s, TemplatePalette p, float spacing, float top)
    {
        int nx = (int)(s.Width / spacing);
        float ox = (s.Width - nx * spacing) / 2;
        float start = top > 0 ? top : (s.Height - (int)(s.Height / spacing) * spacing) / 2;
        for (float y = start; y <= s.Height - 4; y += spacing)
            for (int i = 0; i <= nx; i++)
                c.Dot(new(ox + i * spacing, y), 0.32f, p.StrongLine);
    }

    private static void Cornell(ITemplateCanvas c, SizeMm s, TemplatePalette p)
    {
        float header = 28, summary = MathF.Min(55, s.Height * 0.2f), cue = MathF.Min(62, s.Width * 0.3f);
        for (float y = header + 8; y < s.Height - summary - 2; y += 8)
            c.Line(new(cue, y), new(s.Width - 10, y), Hair, p.Line);
        c.Line(new(0, header), new(s.Width, header), 0.4f, p.StrongLine);
        c.Line(new(cue, header), new(cue, s.Height - summary), 0.4f, p.StrongLine);
        c.Line(new(0, s.Height - summary), new(s.Width, s.Height - summary), 0.4f, p.StrongLine);
        c.Text("Cues", new(8, header + 7), 3.2f, p.Text);
        c.Text("Notes", new(cue + 6, header + 7), 3.2f, p.Text);
        c.Text("Summary", new(8, s.Height - summary + 7), 3.2f, p.Text);
    }

    private static void Handwriting(ITemplateCanvas c, SizeMm s, TemplatePalette p)
    {
        const float x = 12f, groupHeight = 15f, gap = 7f;
        for (float y = 20; y + groupHeight < s.Height - 10; y += groupHeight + gap)
        {
            c.Line(new(x, y), new(s.Width - x, y), Hair, p.Line);                         // ascender
            c.Line(new(x, y + 5), new(s.Width - x, y + 5), Hair, p.Line, dashed: true);   // x-height
            c.Line(new(x, y + 10), new(s.Width - x, y + 10), Thin, p.StrongLine);          // baseline
            c.Line(new(x, y + 15), new(s.Width - x, y + 15), Hair, p.Line);                // descender
        }
    }

    private static void Music(ITemplateCanvas c, SizeMm s, TemplatePalette p)
    {
        const float lineGap = 2f, staveGap = 13f, margin = 15f;
        for (float y = 22; y + 4 * lineGap < s.Height - 14; y += 4 * lineGap + staveGap)
        {
            for (int i = 0; i < 5; i++)
                c.Line(new(margin, y + i * lineGap), new(s.Width - margin, y + i * lineGap), Thin, p.StrongLine);
            c.Line(new(margin, y), new(margin, y + 4 * lineGap), Thin, p.StrongLine);
            c.Line(new(s.Width - margin, y), new(s.Width - margin, y + 4 * lineGap), Thin, p.StrongLine);
        }
    }

    private static readonly string[] Weekdays = { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" };

    private static void Daily(ITemplateCanvas c, SizeMm s, TemplatePalette p)
    {
        const float m = 14;
        c.Text("Daily planner", new(m, 18), 6f, p.Text, bold: true);
        c.Text("Date", new(s.Width - m - 60, 18), 3.2f, p.Text);
        c.Line(new(s.Width - m - 48, 18.5f), new(s.Width - m, 18.5f), Hair, p.StrongLine);
        float top = 30, colSplit = s.Width * 0.55f;
        float rowH = (s.Height - top - m) / 16f;
        for (int i = 0; i <= 16; i++)
        {
            float y = top + i * rowH;
            c.Line(new(m, y), new(colSplit - 4, y), Hair, i == 0 ? p.StrongLine : p.Line);
            if (i < 16) c.Text($"{6 + i:00}:00", new(m + 1, y + 4.5f), 2.6f, p.Text);
        }
        c.Line(new(m + 14, top), new(m + 14, top + 16 * rowH), Hair, p.Line);
        float rx = colSplit + 4, half = top + (s.Height - top - m) * 0.45f;
        c.Text("Priorities", new(rx, top - 2), 3.2f, p.Text, bold: true);
        for (int i = 1; i <= 6; i++)
        {
            float y = top + i * 9;
            c.StrokeRect(new RectF(rx, y - 4, 3.5f, 3.5f), Hair, p.StrongLine);
            c.Line(new(rx + 6, y), new(s.Width - m, y), Hair, p.Line);
        }
        c.Text("Notes", new(rx, half + 4), 3.2f, p.Text, bold: true);
        for (float y = half + 12; y < s.Height - m; y += 8) c.Line(new(rx, y), new(s.Width - m, y), Hair, p.Line);
    }

    private static void Weekly(ITemplateCanvas c, SizeMm s, TemplatePalette p)
    {
        const float m = 12;
        c.Text("Weekly planner", new(m, 17), 6f, p.Text, bold: true);
        float top = 26;
        int cols = s.Width > s.Height ? 4 : 2, rows = 8 / cols;
        float w = (s.Width - 2 * m) / cols, h = (s.Height - top - m) / rows;
        for (int i = 0; i < 8; i++)
        {
            int cx = i % cols, cy = i / cols;
            var r = new RectF(m + cx * w, top + cy * h, w, h);
            c.StrokeRect(r.Inflate(-1.5f), Thin, p.StrongLine);
            c.Text(i < 7 ? Weekdays[i] : "Notes", new(r.X + 4, r.Y + 7), 3.2f, p.Text, bold: true);
            for (float y = r.Y + 14; y < r.Bottom - 4; y += 7) c.Line(new(r.X + 4, y), new(r.Right - 4, y), Hair, p.Line);
        }
    }

    private static void Monthly(ITemplateCanvas c, SizeMm s, TemplatePalette p)
    {
        const float m = 12;
        c.Text("Month", new(m, 18), 6f, p.Text, bold: true);
        c.Line(new(m + 26, 18.5f), new(m + 90, 18.5f), Hair, p.StrongLine);
        float top = 34, w = (s.Width - 2 * m) / 7, h = (s.Height - top - m - 40) / 6;
        for (int d = 0; d < 7; d++) c.Text(Weekdays[d][..3], new(m + d * w + 2, top - 3), 3f, p.Text, bold: true);
        for (int r = 0; r <= 6; r++) c.Line(new(m, top + r * h), new(s.Width - m, top + r * h), Thin, p.StrongLine);
        for (int col = 0; col <= 7; col++) c.Line(new(m + col * w, top), new(m + col * w, top + 6 * h), Thin, p.StrongLine);
        float ny = top + 6 * h + 8;
        c.Text("Notes", new(m, ny + 3), 3.2f, p.Text, bold: true);
        for (float y = ny + 10; y < s.Height - m; y += 7) c.Line(new(m, y), new(s.Width - m, y), Hair, p.Line);
    }

    private static void Todo(ITemplateCanvas c, SizeMm s, TemplatePalette p)
    {
        const float m = 16;
        c.Text("To-do", new(m, 20), 7f, p.Text, bold: true);
        c.Line(new(m, 26), new(s.Width - m, 26), Thin, p.StrongLine);
        for (float y = 38; y < s.Height - m; y += 10)
        {
            c.StrokeRect(new RectF(m, y - 5, 4.5f, 4.5f), Thin, p.StrongLine);
            c.Line(new(m + 8, y), new(s.Width - m, y), Hair, p.Line);
        }
    }

    private static void JournalHeader(ITemplateCanvas c, SizeMm s, TemplatePalette p)
    {
        const float m = 16;
        c.Line(new(m, 30), new(s.Width - m, 30), Thin, p.StrongLine);
        var box = new RectF(s.Width - m - 42, 12, 42, 12);
        c.StrokeRect(box, Hair, p.StrongLine);
        c.Text("Date", new(box.X + 3, box.Y + 8), 3f, p.Text);
    }
}
