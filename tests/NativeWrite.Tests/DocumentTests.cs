using System.Numerics;
using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Layout;
using NativeWrite.Core.Templates;

namespace NativeWrite.Tests;

public class DocumentTests
{
    [Fact]
    public void NewDocument_IsOneA4PortraitPage()
    {
        var d = NoteDocument.CreateNew("Test", PageSettings.Default);
        Assert.Single(d.Pages);
        Assert.Equal(210f, d.Pages[0].Size.Width);
        Assert.Equal(297f, d.Pages[0].Size.Height);
    }

    [Fact]
    public void UndoRedo_RestoresExactContentAndOrder()
    {
        var d = NoteDocument.CreateNew("T", PageSettings.Default);
        var undo = new UndoManager(d);
        var page = d.Pages[0];
        var a = TestUtil.Line(0, 0, 10, 10); var b = TestUtil.Line(0, 20, 10, 30); var c = TestUtil.Line(0, 40, 10, 50);
        undo.Execute(new ReplaceContentCommand("ink", page, addStrokes: new[] { a }));
        undo.Execute(new ReplaceContentCommand("ink", page, addStrokes: new[] { b }));
        undo.Execute(new ReplaceContentCommand("ink", page, addStrokes: new[] { c }));
        // Erase the middle stroke, replace with two fragments.
        var frag = new[] { TestUtil.Line(0, 20, 4, 24), TestUtil.Line(6, 26, 10, 30) };
        undo.Execute(new ReplaceContentCommand("erase", page, removeStrokes: new[] { b }, addStrokes: frag, insertAtRemovedPosition: true));
        Assert.Equal(new[] { a, frag[0], frag[1], c }, page.Strokes);
        undo.Undo();
        Assert.Equal(new[] { a, b, c }, page.Strokes);
        undo.Redo();
        Assert.Equal(4, page.Strokes.Count);
        undo.Undo(); undo.Undo(); undo.Undo(); undo.Undo();
        Assert.Empty(page.Strokes);
        Assert.False(undo.CanUndo);
    }

    [Fact]
    public void TransformUndo_RestoresOriginalStrokes()
    {
        var d = NoteDocument.CreateNew("T", PageSettings.Default);
        var undo = new UndoManager(d);
        var page = d.Pages[0];
        var a = TestUtil.Line(0, 0, 10, 10);
        undo.Execute(new ReplaceContentCommand("ink", page, addStrokes: new[] { a }));
        var moved = a.Transformed(Matrix3x2.CreateTranslation(50, 0));
        undo.Execute(new ReplaceContentCommand("move", page, new[] { a }, new[] { moved }, insertAtRemovedPosition: true));
        Assert.Same(moved, page.Strokes[0]);
        undo.Undo();
        Assert.Same(a, page.Strokes[0]);
        Assert.Single(page.Strokes);
    }

    [Fact]
    public void PageCommands_InsertDeleteMove_AreUndoable()
    {
        var d = NoteDocument.CreateNew("T", PageSettings.Default);
        var undo = new UndoManager(d);
        var p0 = d.Pages[0];
        var p1 = d.CreateBlankPage();
        undo.Execute(new InsertPageCommand(1, p1));
        undo.Execute(new MovePageCommand(1, 0));
        Assert.Same(p1, d.Pages[0]);
        undo.Execute(new DeletePageCommand(p0));
        Assert.Single(d.Pages);
        undo.Undo(); undo.Undo();
        Assert.Same(p0, d.Pages[0]);
        undo.Execute(new DeletePageCommand(p0));
        undo.Execute(new DeletePageCommand(p1));
        Assert.Single(d.Pages); // never zero pages
        undo.Undo();
        Assert.Contains(p1, d.Pages);
    }

    [Fact]
    public void Template_ChangePreservesContent()
    {
        var d = NoteDocument.CreateNew("T", PageSettings.Default);
        var undo = new UndoManager(d);
        var a = TestUtil.Line(0, 0, 10, 10);
        undo.Execute(new ReplaceContentCommand("ink", d.Pages[0], addStrokes: new[] { a }));
        undo.Execute(new SetTemplateCommand(d, d.Pages, TemplateIds.GridSmall, alsoForNewPages: true));
        Assert.Equal(TemplateIds.GridSmall, d.Pages[0].TemplateId);
        Assert.Equal(TemplateIds.GridSmall, d.CreateBlankPage().TemplateId);
        Assert.Same(a, d.Pages[0].Strokes[0]);
        undo.Undo();
        Assert.Equal(TemplateIds.Blank, d.Pages[0].TemplateId);
    }

    [Fact]
    public void Orientation_RotatesPagesAndKeepsInk()
    {
        var d = NoteDocument.CreateNew("T", PageSettings.Default);
        var undo = new UndoManager(d);
        undo.Execute(new ChangeSettingsCommand(d, d.Settings with { Orientation = PageOrientation.Landscape }));
        Assert.Equal(new SizeMm(297, 210), d.Pages[0].Size);
        undo.Undo();
        Assert.Equal(new SizeMm(210, 297), d.Pages[0].Size);
    }

    [Fact]
    public void Snapshot_TracksOnlyDirtyPages()
    {
        var d = NoteDocument.CreateNew("T", PageSettings.Default);
        var undo = new UndoManager(d);
        undo.Execute(new InsertPageCommand(1, d.CreateBlankPage()));
        d.TakeSnapshot();
        Assert.False(d.IsDirty);
        undo.Execute(new ReplaceContentCommand("ink", d.Pages[1], addStrokes: new[] { TestUtil.Line(0, 0, 5, 5) }));
        var snap = d.TakeSnapshot();
        Assert.False(snap.Pages[0].ContentDirty);
        Assert.True(snap.Pages[1].ContentDirty);
    }

    [Fact]
    public void AllTemplates_RenderWithoutErrors_InBothOrientations()
    {
        var canvas = new CountingCanvas();
        foreach (var t in TemplateRegistry.All)
        {
            t.Render(canvas, SizeMm.A4Portrait, NativeWrite.Core.Ink.ArgbColor.White);
            t.Render(canvas, SizeMm.A4Landscape, NativeWrite.Core.Ink.ArgbColor.FromRgb(0x1C1C1E));
        }
        Assert.True(TemplateRegistry.All.Count >= 23);
        Assert.True(canvas.Calls > 1000);
        foreach (var cat in new[] { TemplateCategory.Basic, TemplateCategory.Academic, TemplateCategory.Planners, TemplateCategory.Journals })
            Assert.NotEmpty(TemplateRegistry.InCategory(cat));
    }

    private sealed class CountingCanvas : ITemplateCanvas
    {
        public int Calls;
        public void FillRect(RectF r, NativeWrite.Core.Ink.ArgbColor c) => Calls++;
        public void StrokeRect(RectF r, float w, NativeWrite.Core.Ink.ArgbColor c) => Calls++;
        public void Line(Vector2 a, Vector2 b, float w, NativeWrite.Core.Ink.ArgbColor c, bool d = false) { Assert.True(float.IsFinite(a.X + b.Y)); Calls++; }
        public void Dot(Vector2 c, float r, NativeWrite.Core.Ink.ArgbColor col) => Calls++;
        public void Text(string t, Vector2 o, float s, NativeWrite.Core.Ink.ArgbColor c, bool b = false) => Calls++;
    }
}

public class LayoutTests
{
    private static IReadOnlyList<SizeMm> A4(int n) => Enumerable.Repeat(SizeMm.A4Portrait, n).ToList();

    [Fact]
    public void Vertical_StacksWithGaps_AndHitTests()
    {
        var l = new PageLayout(); l.Update(A4(3), ScrollDirection.Vertical);
        Assert.Equal(297 + PageLayout.PageGap, l.PageRects[1].Y, 3);
        Assert.Equal(1, l.HitTest(new Vector2(100, 400)));
        Assert.Equal(-1, l.HitTest(new Vector2(100, 300))); // in the gap
        Assert.Equal((0, 1), l.VisibleRange(new RectF(0, 100, 210, 300)));
    }

    [Fact]
    public void TwoPage_PlacesSpreadsSideBySide()
    {
        var l = new PageLayout(); l.Update(A4(4), ScrollDirection.TwoPageHorizontal);
        Assert.Equal(l.PageRects[0].Y, l.PageRects[1].Y);
        Assert.True(l.PageRects[1].X > l.PageRects[0].Right);
        Assert.True(l.PageRects[2].X - l.PageRects[1].Right > l.PageRects[1].X - l.PageRects[0].Right);
        Assert.Equal(3, l.HitTest(l.PageRects[3].Center));
    }

    [Fact]
    public void LargeDocument_QueriesAreFast()
    {
        var l = new PageLayout(); l.Update(A4(1000), ScrollDirection.Vertical);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 100_000; i++) l.VisibleRange(new RectF(0, i % 1000 * 305f, 210, 400));
        Assert.True(sw.ElapsedMilliseconds < 500);
        Assert.Equal(999, l.HitTest(l.PageRects[999].Center));
    }

    [Fact]
    public void Viewport_ZoomKeepsFocalPointAnchored()
    {
        var v = new Viewport(); v.SetSize(new Vector2(1000, 800));
        v.Set(1f, new Vector2(10, 10));
        var focal = new Vector2(300, 200);
        var before = v.ScreenToWorld(focal);
        v.ZoomAt(focal, 2.5f);
        Assert.Equal(before.X, v.ScreenToWorld(focal).X, 3);
        Assert.Equal(before.Y, v.ScreenToWorld(focal).Y, 3);
        Assert.Equal(2.5f, v.Zoom, 3);
    }

    [Fact]
    public void Viewport_FitWidth_And_Clamp()
    {
        var v = new Viewport(); v.SetSize(new Vector2(1000, 800));
        var page = new RectF(0, 0, 210, 297);
        v.FitWidth(page, 0);
        Assert.Equal(1000f, page.Width * v.Scale, 1);
        v.PanByScreen(new Vector2(0, 100000));
        Assert.True(v.Clamp(page));
        Assert.True(v.VisibleWorld.Top >= -PageLayout.Margin - 0.01f);
    }
}
