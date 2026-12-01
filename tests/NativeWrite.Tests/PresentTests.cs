using NativeWrite.Core.Document;
using NativeWrite.Core.Ink;
using NativeWrite.Present.Annotations;
using NativeWrite.Present.Engine;
using NativeWrite.Present.Providers;

namespace NativeWrite.Tests;

public class PresentTests
{
    private static DeckEngine NewDeck(int slides = 3)
    {
        Assert.True(DeckEngine.Available, "native/nwdeck must be built (cargo build --release) before running tests");
        var e = new DeckEngine();
        e.New();
        for (int i = 0; i < slides; i++) e.Execute("slide.new", new { layout = "titleOnly", title = $"Slide {i + 1}" });
        return e;
    }

    [Fact]
    public void Engine_EditsSavesAndReopensPptx()
    {
        using var e = NewDeck();
        var st = e.State;
        Assert.True(st.SlideCount >= 3);
        Assert.Equal(st.SlideCount, st.SlideIds.Distinct().Count());
        Assert.True(st.CanUndo);
        var path = Path.Combine(TestUtil.TempDir(), "deck.pptx");
        e.SaveAs(path);
        Assert.False(e.State.Dirty);
        using var f = new DeckEngine();
        f.Open(path);
        Assert.Equal(st.SlideCount, f.State.SlideCount);
        Assert.Throws<DeckCommandException>(() => f.Execute("no.such.command"));
    }

    [Fact]
    public void Snapshot_RendersSlidesOnBackgroundThreads()
    {
        using var e = NewDeck();
        using var snap = e.Snapshot()!;
        Assert.True(snap.SlideWidthPt > snap.SlideHeightPt);
        var results = Enumerable.Range(0, snap.SlideCount).AsParallel().Select(i => snap.Render(i, 160, 90)).ToList();
        Assert.All(results, r => Assert.NotNull(r));
        // Editing while a snapshot exists leaves the snapshot unchanged.
        e.Execute("slide.new", new { layout = "blank" });
        Assert.Equal(results.Count, snap.SlideCount);
    }

    [Fact]
    public void Show_PlaysAndEnds()
    {
        using var e = NewDeck(2);
        Assert.True(e.StartShow(0));
        var buf = new byte[96 * 54 * 4];
        Assert.NotNull(e.RenderShowFrame(buf, 96, 54));
        ShowInfo info = e.ShowInfo;
        for (int i = 0; i < 20 && !info.Ended; i++) info = e.ShowNext();
        Assert.True(info.Ended);
        e.EndShow();
        Assert.True(e.ShowInfo.Closed);
    }

    [Fact]
    public void Annotations_FollowSlidesThroughReorder_AndCommitIntoPptx()
    {
        using var e = NewDeck(3);
        var st = e.State;
        var ann = new SlideAnnotations("Deck", st.SlideIds, st.SlideWidth, st.SlideHeight);
        Assert.Equal(st.SlideCount, ann.Layer.Pages.Count);
        Assert.False(ann.Layer.Settings.AutoAddPages);
        var target = st.SlideIds[2];
        var stroke = TestUtil.Line(20, 20, 80, 40);
        new UndoManager(ann.Layer).Execute(new ReplaceContentCommand("ink", ann.Layer.Pages[2], addStrokes: new[] { stroke }));

        // Move that slide to the front; its ink must move with it.
        e.Execute("slide.move", new { from = 2, to = 0 });
        st = e.State;
        ann.Sync(st.SlideIds, st.SlideWidth, st.SlideHeight);
        Assert.Equal(0, ann.IndexOf(target));
        Assert.Same(stroke, Assert.Single(ann.PageFor(target)!.Strokes));

        // Commit into the presentation as real ink.
        var cmd = ann.CommitToPresentation(e, 0);
        Assert.NotNull(cmd);
        cmd!.Do(ann.Layer);
        Assert.Empty(ann.Layer.Pages[0].Strokes);
        e.Execute("slide.go", new { index = 0 });
        Assert.Contains("ink", e.Execute("slide.inspect")!.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Annotations_ExportToPdfAndNotebook()
    {
        using var e = NewDeck(2);
        var st = e.State;
        var ann = new SlideAnnotations("Lesson", st.SlideIds, st.SlideWidth, st.SlideHeight);
        new UndoManager(ann.Layer).Execute(new ReplaceContentCommand("ink", ann.Layer.Pages[1], addStrokes: new[] { TestUtil.Line(10, 10, 100, 50) }));
        using var snap = e.Snapshot()!;
        var (doc, assets) = ann.BuildNotebook(snap, 640);
        Assert.Equal(st.SlideCount, doc.Pages.Count);
        Assert.Equal(st.SlideCount, assets.Count);
        Assert.All(doc.Pages, p => Assert.True(Assert.Single(p.Images).Locked));
        using var ms = new MemoryStream();
        ann.ExportPdf(snap, ms, 640);
        var pdf = System.Text.Encoding.Latin1.GetString(ms.ToArray());
        Assert.StartsWith("%PDF", pdf);
        Assert.Contains("/Subtype /Image", pdf);
        // PDF pages have the slide's own aspect (16:9 by default), not A4.
        Assert.Contains("/MediaBox [0 0 ", pdf);
        Assert.DoesNotContain("841.89", pdf);
    }

    [Fact]
    public void ProviderSelection_PrefersPowerPoint_ThenFallsBack()
    {
        var detected = new[]
        {
            new ProviderInfo(ProviderKind.LibreOffice, "LO", true, "/lo", "7", ProviderCapabilities.Play | ProviderCapabilities.OverlayPlayback),
            new ProviderInfo(ProviderKind.Integrated, "NW", true, null, "1", ProviderCapabilities.Edit | ProviderCapabilities.Play | ProviderCapabilities.InAppPlayback),
            new ProviderInfo(ProviderKind.PowerPoint, "PP", true, "/pp", "16", ProviderCapabilities.Play | ProviderCapabilities.OverlayPlayback),
            new ProviderInfo(ProviderKind.OpenOffice, "OO", false, null, null, ProviderCapabilities.Play),
        };
        var order = ProviderSelector.PlaybackCandidates(detected).Select(p => p.Kind).ToList();
        Assert.Equal(new[] { ProviderKind.PowerPoint, ProviderKind.Integrated, ProviderKind.LibreOffice }, order);
        var pref = ProviderSelector.PlaybackCandidates(detected, ProviderKind.LibreOffice).Select(p => p.Kind).First();
        Assert.Equal(ProviderKind.LibreOffice, pref);
        Assert.Equal(ProviderKind.Integrated, ProviderSelector.Editor(detected)!.Kind);

        var (started, failures) = ProviderSelector.StartWithFallbackAsync(ProviderSelector.PlaybackCandidates(detected),
            p => Task.FromResult(p.Kind == ProviderKind.PowerPoint ? "COM server failed to start" : null)).GetAwaiter().GetResult();
        Assert.Equal(ProviderKind.Integrated, started!.Kind);
        Assert.Equal(ProviderKind.PowerPoint, Assert.Single(failures).Provider.Kind);

        var (none, all) = ProviderSelector.StartWithFallbackAsync(ProviderSelector.PlaybackCandidates(detected), _ => Task.FromResult<string?>("no")).GetAwaiter().GetResult();
        Assert.Null(none);
        Assert.Equal(3, all.Count);
    }
}

public class RecentDocumentsTests
{
    [Fact]
    public void TouchRecent_MovesToFront_DedupesCaseInsensitively_AndCaps()
    {
        var p = new NativeWrite.Core.Settings.AppPreferences();
        for (int i = 0; i < 60; i++) p.TouchRecent($@"C:\docs\file{i}.pdf", DocumentKind.Pdf);
        Assert.Equal(50, p.RecentDocuments.Count);
        p.TouchRecent(@"C:\DOCS\file30.PDF", DocumentKind.Pdf);
        Assert.Equal(50, p.RecentDocuments.Count);
        Assert.Equal(@"C:\DOCS\file30.PDF", p.RecentDocuments[0].Path);
        Assert.Single(p.RecentDocuments, r => r.Path.Equals(@"c:\docs\file30.pdf", StringComparison.OrdinalIgnoreCase));
        // Survives the preferences round-trip used by both the app and the capture companion.
        var back = NativeWrite.Core.Settings.AppPreferences.Deserialize(p.Serialize());
        Assert.Equal(DocumentKind.Pdf, back.RecentDocuments[0].Kind);
    }
}

public class CaptureButtonStateTests
{
    [Fact]
    public void RoundTrips_AndDefaultsToHiddenWhenMissingOrCorrupt()
    {
        var dir = TestUtil.TempDir();
        var path = Path.Combine(dir, "capture-button.txt");
        Assert.False(NativeWrite.Ipc.CaptureButtonState.Load(path).Visible);

        new NativeWrite.Ipc.CaptureButtonState(true, -1200, 340).Save(path); // negative X: a display left of the primary
        var back = NativeWrite.Ipc.CaptureButtonState.Load(path);
        Assert.Equal(new NativeWrite.Ipc.CaptureButtonState(true, -1200, 340), back);

        (back with { Visible = false }).Save(path);
        Assert.Equal(new NativeWrite.Ipc.CaptureButtonState(false, -1200, 340), NativeWrite.Ipc.CaptureButtonState.Load(path));

        new NativeWrite.Ipc.CaptureButtonState(true, null, null).Save(path);
        Assert.Equal(new NativeWrite.Ipc.CaptureButtonState(true, null, null), NativeWrite.Ipc.CaptureButtonState.Load(path));

        File.WriteAllText(path, "garbage here");
        Assert.False(NativeWrite.Ipc.CaptureButtonState.Load(path).Visible);
    }
}
