using System.Numerics;
using Microsoft.Graphics.Canvas;
using NativeWrite.Core.Diagnostics;
using NativeWrite.Core.Document;
using NativeWrite.Core.Geometry;
using NativeWrite.Core.Ink;
using NativeWrite.Core.Input;
using NativeWrite.Core.Settings;
using NativeWrite.App.Rendering;

namespace NativeWrite.App.Editor;

/// <summary>Callbacks from the controller to the visual host.</summary>
public interface IEditorSurface
{
    CanvasDevice? Device { get; }
    void InvalidateDry();
    void InvalidateWet();
    void StartAnimation();
    void ScheduleSettle();
    void ShowSelectionMenu(RectF screenBounds, SelectionInfo info);
    void HideSelectionMenu();
    void ShowPasteMenu(Vector2 screen);
    void ViewChanged(int currentPage, int pageCount);
}

/// <summary>A tool implemented by the hosting screen (e.g. PDF text selection), in page millimetres.</summary>
public interface IExternalTool
{
    void Begin(int pageIndex, Vector2 pageMm);
    void Continue(int pageIndex, Vector2 pageMm);
    void End(int pageIndex, Vector2 pageMm);
}

public sealed record SelectionInfo(int StrokeCount, int ImageCount, bool AnyLocked, bool SingleImage, bool Cropping);

internal enum GestureKind { Ink, StrokeErase, AreaErase, Lasso, MoveSelection, ScaleSelection, Crop, External }

internal sealed class ActiveGesture
{
    public GestureKind Kind;
    public uint PointerId;
    public PointerKind Device;
    public int PageIndex;
    public required Page Page;
    public RectF PageWorld;
    public StrokeStyle Style;
    public readonly List<InkPoint> Points = new(512);
    public bool SawPressure;
    public ulong T0;
    public readonly List<IDocumentCommand> Commands = new();
    public readonly List<Vector2> Lasso = new();
    public Vector2 StartPage, LastPage;
    public Vector2 Anchor;          // scale anchor (page mm)
    public int CropHandle;          // 0..3 corners
}

internal sealed class Selection
{
    public required Page Page;
    public List<Stroke> Strokes = new();
    public List<ImageObject> Images = new();
    public Matrix3x2 Transform = Matrix3x2.Identity;
    public bool Cropping;
    public RectF CropBounds;        // live crop rectangle (page mm) while cropping

    public RectF Bounds
    {
        get
        {
            RectF r = default; bool any = false;
            foreach (var s in Strokes) { r = any ? r.Union(s.Bounds) : s.Bounds; any = true; }
            foreach (var i in Images) { r = any ? r.Union(i.Bounds) : i.Bounds; any = true; }
            return r;
        }
    }
    public bool IsEmpty => Strokes.Count == 0 && Images.Count == 0;
}

/// <summary>
/// Editor logic. Receives routed input (pen/touch/mouse already separated), turns it into
/// document commands, and drives the two render layers: the low-latency "wet" layer for
/// in-progress work and the cached "dry" document layer.
/// </summary>
public sealed class EditorController : IInputSink
{
    private readonly Dictionary<uint, ActiveGesture> _active = new();
    private readonly List<(Stroke Stroke, Matrix3x2 PageToWorld)> _handoff = new();
    private readonly KineticScroller _kinetic = new();
    private Selection? _selection;
    private Vector2? _hover;
    private bool _hoverEraser;
    private static (List<Stroke> Strokes, List<ImageObject> Images, RectF Bounds)? _clipboard;

    internal EditorController(EditorSession session, AppPreferences prefs, DocumentRenderer renderer, IEditorSurface surface)
    {
        Session = session;
        Prefs = prefs;
        Renderer = renderer;
        Surface = surface;
        Router = new InputRouter(this, prefs.BuildInputSettings() with { Inertia = !Theme.ReduceMotion });
        ActiveTool = prefs.ActiveTool;
        Renderer.Document = session.Document;
        Renderer.RelayoutFromDocument();
        Doc.Changed += OnDocumentChanged;
        Renderer.Viewport.Changed += () => Surface.ViewChanged(CurrentPageIndex, Doc.Pages.Count);
    }

    public EditorSession Session { get; }
    public AppPreferences Prefs { get; }
    internal DocumentRenderer Renderer { get; }
    public IEditorSurface Surface { get; }
    public InputRouter Router { get; }
    public NoteDocument Doc => Session.Document;
    public UndoManager Undo => Session.Undo;

    public ToolKind ActiveTool { get; private set; }

    /// <summary>Handles <see cref="ToolKind.TextSelect"/> gestures (PDF text selection).</summary>
    public IExternalTool? ExternalTool { get; set; }
    /// <summary>Gets first refusal on taps (links in PDFs). Return true when handled.</summary>
    public Func<int, Vector2, bool>? TapInterceptor { get; set; }
    /// <summary>Extra drawing on the wet layer in screen DIPs (search hits, text selection).</summary>
    internal Action<CanvasDrawingSession, DocumentRenderer>? ExtraWetDraw { get; set; }
    public event Action? ToolChanged;
    public event Action? SelectionChanged;

    public StrokeStyle CurrentStyle => Prefs.StyleFor(ActiveTool.IsInkTool() ? ActiveTool : Prefs.LastPenTool);

    public int CurrentPageIndex
    {
        get
        {
            var v = Renderer.Viewport;
            int i = Renderer.Layout.NearestIndex(v.ScreenToWorld(v.Size / 2));
            return Math.Max(0, i);
        }
    }

    public void SetTool(ToolKind tool)
    {
        if (tool.IsInkTool()) Prefs.LastPenTool = tool == ToolKind.Highlighter ? Prefs.LastPenTool : tool;
        if (tool.IsEraser()) Prefs.LastEraser = tool;
        if (tool != ToolKind.Lasso) ClearSelection();
        ActiveTool = tool;
        Prefs.ActiveTool = tool;
        ToolChanged?.Invoke();
        Surface.InvalidateWet();
    }

    public void UpdateInputSettings() => Router.Settings = Prefs.BuildInputSettings() with { Inertia = !Theme.ReduceMotion };

    private void OnDocumentChanged(DocumentChange c)
    {
        if (c.Kind is ChangeKind.Structure or ChangeKind.Settings || (c.Kind == ChangeKind.Appearance && c.Page is not null))
        {
            Renderer.RelayoutFromDocument();
            if (c.Kind == ChangeKind.Settings) Renderer.InvalidateAll();
            Renderer.Viewport.Clamp(Renderer.Layout.ContentBounds);
        }
        Surface.InvalidateDry();
        Surface.ViewChanged(CurrentPageIndex, Doc.Pages.Count);
    }

    // ---- Viewport --------------------------------------------------------------------------

    public void FitInitialView()
    {
        var v = Renderer.Viewport;
        var layout = Renderer.Layout;
        if (layout.Count == 0) return;
        var view = Doc.View;
        if (view.Zoom > 0)
        {
            v.Set(view.Zoom, new Vector2(view.OffsetX, view.OffsetY));
            v.Clamp(layout.ContentBounds);
            return;
        }
        FitWidth(0);
    }

    public void FitWidth(int? pageIndex = null)
    {
        var v = Renderer.Viewport;
        var rect = Renderer.Layout.PageRects[Math.Clamp(pageIndex ?? CurrentPageIndex, 0, Renderer.Layout.Count - 1)];
        v.FitWidth(rect, 24);
        if (v.Zoom > 1.6f) v.ZoomAt(v.WorldToScreen(new Vector2(rect.Center.X, rect.Y)), 1.6f / v.Zoom);
        v.Set(v.Zoom, new Vector2(rect.Center.X - v.Size.X / 2 / v.Scale, rect.Y - 16 / v.Scale));
        AfterViewportChange();
    }

    public void FitPage(float padding = 24)
    {
        Renderer.Viewport.FitPage(Renderer.Layout.PageRects[LockedPage ?? CurrentPageIndex], padding);
        AfterViewportChange();
    }

    public void GoToPage(int index)
    {
        index = Math.Clamp(index, 0, Renderer.Layout.Count - 1);
        Renderer.Viewport.ScrollTo(Renderer.Layout.PageRects[index], Doc.Settings.Scroll == ScrollDirection.Vertical);
        AfterViewportChange();
    }

    public void ZoomBy(float factor) => ZoomAt(Renderer.Viewport.Size / 2, factor);

    /// <summary>Slide shows: keep the view on this page (pinch-zoom and pan stay inside it).</summary>
    public int? LockedPage { get; set; }

    private RectF ClampBounds => LockedPage is int lp && lp >= 0 && lp < Renderer.Layout.Count ? Renderer.Layout.PageRects[lp] : Renderer.Layout.ContentBounds;

    private void AfterViewportChange()
    {
        Renderer.Viewport.Clamp(ClampBounds, LockedPage is null ? NativeWrite.Core.Layout.PageLayout.Margin : 0);
        var v = Renderer.Viewport;
        Doc.View = new ViewState(CurrentPageIndex, v.Zoom, v.Offset.X, v.Offset.Y);
        RepositionSelectionMenu();
        Surface.InvalidateDry();
        Surface.InvalidateWet();
    }

    public void GestureStarted()
    {
        _kinetic.Stop();
        Renderer.Interacting = true;
        Surface.HideSelectionMenu();
    }

    public void Pan(Vector2 deltaDip)
    {
        Renderer.Viewport.PanByScreen(deltaDip);
        Renderer.Interacting = true;
        AfterViewportChange();
        Surface.ScheduleSettle();
    }

    public void Manipulate(Vector2 previousCentroid, Vector2 centroid, float scale)
    {
        Renderer.Viewport.Manipulate(previousCentroid, centroid, scale);
        AfterViewportChange();
    }

    public void ZoomAt(Vector2 focal, float factor)
    {
        Renderer.Interacting = true;
        Renderer.Viewport.ZoomAt(focal, factor);
        AfterViewportChange();
        Surface.ScheduleSettle();
    }

    public void GestureEnded(Vector2 velocity)
    {
        if (velocity != Vector2.Zero)
        {
            _kinetic.Start(velocity);
            if (_kinetic.IsActive) { Surface.StartAnimation(); return; }
        }
        Settle();
    }

    /// <summary>Called by the host once interaction has stopped: re-rasterise at the final zoom.</summary>
    public void Settle()
    {
        if (_kinetic.IsActive || Router.IsGesturing) return;
        Renderer.Interacting = false;
        RepositionSelectionMenu();
        Surface.InvalidateDry();
    }

    /// <summary>Animation tick (only subscribed while kinetic scrolling). Returns false when done.</summary>
    public bool Tick(float dt)
    {
        if (!_kinetic.IsActive) { Settle(); return false; }
        var d = _kinetic.Step(dt);
        Renderer.Viewport.PanByScreen(d);
        if (Renderer.Viewport.Clamp(ClampBounds, LockedPage is null ? NativeWrite.Core.Layout.PageLayout.Margin : 0)) _kinetic.Stop();
        AfterViewportChange();
        if (!_kinetic.IsActive) { Settle(); return false; }
        return true;
    }

    // ---- Ink -------------------------------------------------------------------------------

    private (int Index, Page Page, RectF World) PageAt(Vector2 world)
    {
        int i = Renderer.Layout.HitTest(world);
        if (i < 0) i = Math.Max(0, Renderer.Layout.NearestIndex(world));
        return (i, Doc.Pages[i], Renderer.Layout.PageRects[i]);
    }

    private InkPoint ToPagePoint(ActiveGesture g, PointerSample s)
    {
        var w = Renderer.Viewport.ScreenToWorld(s.Position);
        float pressure = s.HasPressure ? s.Pressure : InkPoint.NominalPressure;
        if (g.Device == PointerKind.Pen && s.HasPressure && MathF.Abs(s.Pressure - 0.5f) > 0.002f) g.SawPressure = true;
        if (g.T0 == 0) g.T0 = s.TimestampUs;
        return new InkPoint(w.X - g.PageWorld.X, w.Y - g.PageWorld.Y, pressure,
            (sbyte)Math.Clamp(s.TiltX, -90, 90), (sbyte)Math.Clamp(s.TiltY, -90, 90), (uint)((s.TimestampUs - g.T0) / 1000));
    }

    public void InkBegin(uint pointerId, PointerKind kind, InkIntent intent, PointerSample sample)
    {
        _kinetic.Stop();
        var tool = intent switch
        {
            InkIntent.Eraser => Prefs.LastEraser,
            InkIntent.Lasso => ToolKind.Lasso,
            _ => ActiveTool,
        };
        var world = Renderer.Viewport.ScreenToWorld(sample.Position);
        var (index, page, rect) = PageAt(world);
        var g = new ActiveGesture { PointerId = pointerId, Device = kind, PageIndex = index, Page = page, PageWorld = rect, Style = Prefs.StyleFor(tool.IsInkTool() ? tool : ToolKind.Ballpoint) };
        var pagePt = world - rect.TopLeft;
        g.StartPage = g.LastPage = pagePt;

        if (tool == ToolKind.Lasso && _selection is { } sel && sel.Page == page)
        {
            int handle = HitHandle(sel, sample.Position);
            if (sel.Cropping && handle >= 0) { g.Kind = GestureKind.Crop; g.CropHandle = handle; }
            else if (handle >= 0 && !sel.Images.Any(i => i.Locked))
            {
                g.Kind = GestureKind.ScaleSelection;
                var b = sel.Bounds;
                g.Anchor = handle switch { 0 => new(b.Right, b.Bottom), 1 => new(b.Left, b.Bottom), 2 => new(b.Right, b.Top), _ => new(b.Left, b.Top) };
            }
            else if (sel.Bounds.Inflate(2).Contains(pagePt) && !sel.Cropping && !sel.Images.Any(i => i.Locked)) g.Kind = GestureKind.MoveSelection;
            else { ClearSelection(); g.Kind = GestureKind.Lasso; }
            if (g.Kind is GestureKind.MoveSelection or GestureKind.ScaleSelection)
            {
                Renderer.HiddenPage = page.Id;
                foreach (var s in sel.Strokes) Renderer.HiddenStrokes.Add(s.Id);
                foreach (var im in sel.Images) Renderer.HiddenImages.Add(im.Id);
                Surface.HideSelectionMenu();
                Surface.InvalidateDry();
            }
        }
        else
        {
            if (_selection is not null) ClearSelection();
            g.Kind = tool switch
            {
                ToolKind.StrokeEraser => GestureKind.StrokeErase,
                ToolKind.AreaEraser => GestureKind.AreaErase,
                ToolKind.Lasso => GestureKind.Lasso,
                ToolKind.TextSelect when ExternalTool is not null => GestureKind.External,
                _ => GestureKind.Ink,
            };
        }

        _active[pointerId] = g;
        switch (g.Kind)
        {
            case GestureKind.Ink: g.Points.Add(ToPagePoint(g, sample)); break;
            case GestureKind.Lasso: g.Lasso.Add(pagePt); break;
            case GestureKind.External: ExternalTool!.Begin(index, pagePt); break;
            case GestureKind.StrokeErase:
            case GestureKind.AreaErase: EraseAt(g, pagePt, pagePt); break;
        }
        Surface.InvalidateWet();
    }

    public void InkContinue(uint pointerId, ReadOnlySpan<PointerSample> samples)
    {
        if (!_active.TryGetValue(pointerId, out var g)) return;
        foreach (var s in samples)
        {
            var world = Renderer.Viewport.ScreenToWorld(s.Position);
            var pagePt = world - g.PageWorld.TopLeft;
            switch (g.Kind)
            {
                case GestureKind.Ink:
                    g.Points.Add(ToPagePoint(g, s));
                    break;
                case GestureKind.Lasso:
                    if (Vector2.DistanceSquared(g.Lasso[^1], pagePt) > 0.25f) g.Lasso.Add(pagePt);
                    break;
                case GestureKind.External:
                    ExternalTool?.Continue(g.PageIndex, pagePt);
                    break;
                case GestureKind.StrokeErase:
                case GestureKind.AreaErase:
                    EraseAt(g, g.LastPage, pagePt);
                    break;
                case GestureKind.MoveSelection when _selection is not null:
                {
                    var d = pagePt - g.StartPage;
                    _selection.Transform = Matrix3x2.CreateTranslation(d);
                    break;
                }
                case GestureKind.ScaleSelection when _selection is not null:
                {
                    var b = _selection.Bounds;
                    float d0 = Vector2.Distance(g.Anchor, g.StartPage), d1 = Vector2.Distance(g.Anchor, pagePt);
                    float k = Math.Clamp(d0 < 0.5f ? 1 : d1 / d0, 0.1f, 20f);
                    _selection.Transform = Matrix3x2.CreateScale(k, g.Anchor);
                    break;
                }
                case GestureKind.Crop when _selection is { Cropping: true } sel:
                    UpdateCrop(sel, g.CropHandle, pagePt);
                    break;
            }
            g.LastPage = pagePt;
        }
        if (samples.Length > 0)
        {
            double nowUs = System.Diagnostics.Stopwatch.GetTimestamp() * 1e6 / System.Diagnostics.Stopwatch.Frequency;
            double lat = (nowUs - samples[^1].TimestampUs) / 1000.0;
            if (lat is > 0 and < 500) PerfStats.InkLatencyMs.Add(lat);
        }
        Surface.InvalidateWet();
    }

    public void InkEnd(uint pointerId, bool discard)
    {
        if (!_active.Remove(pointerId, out var g)) return;
        switch (g.Kind)
        {
            case GestureKind.Ink when !discard && g.Points.Count > 0:
                CommitStroke(g);
                break;
            case GestureKind.StrokeErase:
            case GestureKind.AreaErase:
                if (g.Commands.Count > 0) Undo.Push(new CompositeCommand("Erase", g.Commands.ToList()));
                break;
            case GestureKind.Lasso when !discard:
                FinishLasso(g);
                break;
            case GestureKind.MoveSelection:
            case GestureKind.ScaleSelection:
                CommitSelectionTransform();
                break;
            case GestureKind.Crop:
                ShowSelectionMenu();
                break;
            case GestureKind.External:
                ExternalTool?.End(g.PageIndex, g.LastPage);
                break;
        }
        Surface.InvalidateWet();
    }

    private void CommitStroke(ActiveGesture g)
    {
        var stroke = new Stroke(g.Style, g.Points.ToArray(), g.SawPressure);
        var page = g.Page;
        long prevRevision = page.Revision;
        var cmds = new List<IDocumentCommand> { new ReplaceContentCommand("Write", page, addStrokes: new[] { stroke }) };

        // Automatically provide more paper.
        if (!Doc.Settings.AutoAddPages)
        {
            // Annotation layers mirror their source document's pages.
        }
        else if (Doc.Settings.Mode == PageMode.Infinite)
        {
            if (stroke.Bounds.Bottom > page.Size.Height - 80)
                cmds.Add(new ResizePageCommand(page, new SizeMm(page.Size.Width, page.Size.Height + 150)));
        }
        else if (g.PageIndex == Doc.Pages.Count - 1 && stroke.Bounds.Bottom > page.Size.Height * 0.66f)
        {
            cmds.Add(new InsertPageCommand(Doc.Pages.Count, Doc.CreateBlankPage(), "Add page"));
        }

        Undo.Execute(cmds.Count == 1 ? cmds[0] : new CompositeCommand("Write", cmds));
        if (Surface.Device is { } device && cmds.Count == 1) Renderer.AppendStrokes(device, page, prevRevision, new[] { stroke });
        // Keep the stroke on the wet layer until the dry layer has redrawn (no flicker).
        _handoff.Add((stroke, Matrix3x2.CreateTranslation(g.PageWorld.TopLeft)));
        Surface.InvalidateDry();
    }

    /// <summary>Called by the host after the dry layer presented a frame.</summary>
    public void DryFramePresented()
    {
        if (_handoff.Count == 0) return;
        _handoff.Clear();
        Surface.InvalidateWet();
    }

    private void EraseAt(ActiveGesture g, Vector2 from, Vector2 to)
    {
        // Area eraser: physical size; stroke eraser: ~8 DIP reach regardless of zoom.
        float radius = g.Kind == GestureKind.AreaErase ? Prefs.EraserSizeMm / 2 : MathF.Max(0.4f, 8f / Renderer.Viewport.Scale);
        var page = g.Page;
        if (g.Kind == GestureKind.StrokeErase)
        {
            var hits = page.Strokes.Where(s => InkHitTesting.HitsStroke(s, from, to, radius)).ToList();
            if (hits.Count == 0) return;
            var cmd = new ReplaceContentCommand("Erase", page, removeStrokes: hits);
            cmd.Do(Doc);
            g.Commands.Add(cmd);
        }
        else
        {
            float len = Vector2.Distance(from, to);
            int steps = Math.Max(1, (int)MathF.Ceiling(len / MathF.Max(0.3f, radius * 0.5f)));
            for (int k = 0; k <= steps; k++)
            {
                var c = Vector2.Lerp(from, to, k / (float)steps);
                var removed = new List<Stroke>();
                var added = new List<Stroke>();
                foreach (var s in page.Strokes)
                {
                    var parts = InkHitTesting.EraseArea(s, c, radius);
                    if (parts is null) continue;
                    removed.Add(s);
                    added.AddRange(parts);
                }
                if (removed.Count == 0) continue;
                var cmd = new ReplaceContentCommand("Erase", page, removed, added, insertAtRemovedPosition: true);
                cmd.Do(Doc);
                g.Commands.Add(cmd);
            }
        }
        Renderer.InvalidatePage(page.Id);
        Surface.InvalidateDry();
    }

    public void EraseAllOnPage()
    {
        var page = Doc.Pages[CurrentPageIndex];
        if (page.Strokes.IsEmpty) return;
        Undo.Execute(new ReplaceContentCommand("Erase all", page, removeStrokes: page.Strokes.ToList()));
    }

    // ---- Selection -------------------------------------------------------------------------

    private void FinishLasso(ActiveGesture g)
    {
        if (g.Lasso.Count < 3) return;
        var poly = g.Lasso.ToArray();
        var bounds = RectF.FromPoints(poly);
        var sel = new Selection { Page = g.Page };
        sel.Strokes = g.Page.Strokes.Where(s => InkHitTesting.IsInLasso(s, poly, bounds)).ToList();
        if (Prefs.LassoSelectsImages)
            sel.Images = g.Page.Images.Where(i => GeometryMath.PointInPolygon(poly, i.Bounds.Center)).ToList();
        if (sel.IsEmpty) return;
        _selection = sel;
        ShowSelectionMenu();
        SelectionChanged?.Invoke();
    }

    public void Tap(Vector2 position, PointerKind kind)
    {
        var world = Renderer.Viewport.ScreenToWorld(position);
        int i = Renderer.Layout.HitTest(world);
        if (_selection is not null) { ClearSelection(); return; }
        if (i < 0) return;
        var page = Doc.Pages[i];
        var p = world - Renderer.Layout.PageRects[i].TopLeft;
        if (TapInterceptor?.Invoke(i, p) == true) return;
        var img = page.Images.LastOrDefault(im => im.Bounds.Contains(p));
        if (img is not null)
        {
            _selection = new Selection { Page = page, Images = new() { img } };
            ShowSelectionMenu();
            SelectionChanged?.Invoke();
            Surface.InvalidateWet();
        }
    }

    public void ContextRequested(Vector2 position)
    {
        if (_selection is not null) { ShowSelectionMenu(); return; }
        if (_clipboard is not null) Surface.ShowPasteMenu(position);
        else Tap(position, PointerKind.Mouse);
    }

    public void Hover(Vector2? position, bool eraser)
    {
        if (_hover == position && _hoverEraser == eraser) return;
        bool before = _hover is not null && (_hoverEraser || ActiveTool == ToolKind.AreaEraser);
        bool after = position is not null && (eraser || ActiveTool == ToolKind.AreaEraser);
        _hover = position;
        _hoverEraser = eraser;
        if (before || after) Surface.InvalidateWet(); // only redraw when an eraser cursor is involved
    }

    public bool HasSelection => _selection is not null;

    public void ClearSelection()
    {
        if (_selection is null) return;
        if (_selection.Cropping) CommitCrop();
        _selection = null;
        Renderer.HiddenStrokes.Clear();
        Renderer.HiddenImages.Clear();
        Renderer.HiddenPage = null;
        Surface.HideSelectionMenu();
        SelectionChanged?.Invoke();
        Surface.InvalidateWet();
        Surface.InvalidateDry();
    }

    private RectF SelectionScreenBounds(Selection sel)
    {
        var pageWorld = Renderer.Layout.PageRects[Math.Max(0, Doc.IndexOf(sel.Page))];
        var b = sel.Cropping ? sel.CropBounds : sel.Bounds.Transform(sel.Transform);
        return Renderer.Viewport.WorldToScreen(b.Offset(pageWorld.X, pageWorld.Y));
    }

    private void ShowSelectionMenu()
    {
        if (_selection is not { } sel) return;
        Surface.ShowSelectionMenu(SelectionScreenBounds(sel), new SelectionInfo(sel.Strokes.Count, sel.Images.Count,
            sel.Images.Any(i => i.Locked), sel.Strokes.Count == 0 && sel.Images.Count == 1, sel.Cropping));
    }

    private void RepositionSelectionMenu()
    {
        if (_selection is not null && !Renderer.Interacting && _active.Count == 0) ShowSelectionMenu();
    }

    private int HitHandle(Selection sel, Vector2 screen)
    {
        var r = SelectionScreenBounds(sel);
        Span<Vector2> corners = stackalloc Vector2[] { new(r.Left, r.Top), new(r.Right, r.Top), new(r.Left, r.Bottom), new(r.Right, r.Bottom) };
        float reach = Router.Settings.TouchDraws ? 36 : 22;
        for (int i = 0; i < 4; i++) if (Vector2.Distance(corners[i], screen) < reach) return i;
        return -1;
    }

    private void CommitSelectionTransform()
    {
        if (_selection is not { } sel) return;
        var m = sel.Transform;
        Renderer.HiddenStrokes.Clear();
        Renderer.HiddenImages.Clear();
        Renderer.HiddenPage = null;
        if (m != Matrix3x2.Identity)
        {
            var newStrokes = sel.Strokes.Select(s => s.Transformed(m)).ToList();
            var newImages = sel.Images.Select(i => i with { Bounds = i.Bounds.Transform(m) }).ToList();
            Undo.Execute(new ReplaceContentCommand(sel.Strokes.Count > 0 ? "Move" : "Move image", sel.Page,
                sel.Strokes, newStrokes, sel.Images, newImages, insertAtRemovedPosition: true));
            sel.Strokes = newStrokes;
            sel.Images = newImages;
            sel.Transform = Matrix3x2.Identity;
        }
        Surface.InvalidateDry();
        ShowSelectionMenu();
    }

    public void DeleteSelection()
    {
        if (_selection is not { } sel) return;
        Undo.Execute(new ReplaceContentCommand("Delete", sel.Page, removeStrokes: sel.Strokes, removeImages: sel.Images));
        _selection = null;
        ClearSelectionState();
    }

    public void CopySelection()
    {
        if (_selection is not { } sel) return;
        _clipboard = (sel.Strokes.ToList(), sel.Images.ToList(), sel.Bounds);
    }

    public void CutSelection() { CopySelection(); DeleteSelection(); }

    public void DuplicateSelection()
    {
        if (_selection is not { } sel) return;
        var offset = new Vector2(8, 8);
        var strokes = sel.Strokes.Select(s => s.CloneWithNewId(offset)).ToList();
        var images = sel.Images.Select(i => i with { Id = Guid.NewGuid(), Bounds = i.Bounds.Offset(offset.X, offset.Y), Locked = false }).ToList();
        Undo.Execute(new ReplaceContentCommand("Duplicate", sel.Page, addStrokes: strokes, addImages: images));
        _selection = new Selection { Page = sel.Page, Strokes = strokes, Images = images };
        ShowSelectionMenu();
        Surface.InvalidateWet();
    }

    public void Paste(Vector2? screen = null)
    {
        if (_clipboard is not { } clip) return;
        var world = Renderer.Viewport.ScreenToWorld(screen ?? Renderer.Viewport.Size / 2);
        var (_, page, rect) = PageAt(world);
        var target = world - rect.TopLeft - new Vector2(clip.Bounds.Width / 2, clip.Bounds.Height / 2);
        var offset = target - clip.Bounds.TopLeft;
        var strokes = clip.Strokes.Select(s => s.CloneWithNewId(offset)).ToList();
        var images = clip.Images.Select(i => i with { Id = Guid.NewGuid(), Bounds = i.Bounds.Offset(offset.X, offset.Y) }).ToList();
        // Images reference assets of the source note; copy them into this note if needed.
        Undo.Execute(new ReplaceContentCommand("Paste", page, addStrokes: strokes, addImages: images));
        ClearSelection();
        _selection = new Selection { Page = page, Strokes = strokes, Images = images };
        if (ActiveTool != ToolKind.Lasso) SetTool(ToolKind.Lasso);
        _selection = new Selection { Page = page, Strokes = strokes, Images = images };
        ShowSelectionMenu();
        Surface.InvalidateWet();
    }

    public bool CanPaste => _clipboard is not null;

    public void ToggleLockSelection()
    {
        if (_selection is not { } sel || sel.Images.Count == 0) return;
        bool lockIt = !sel.Images.Any(i => i.Locked);
        var updated = sel.Images.Select(i => i with { Locked = lockIt }).ToList();
        Undo.Execute(new ReplaceContentCommand(lockIt ? "Lock image" : "Unlock image", sel.Page, removeImages: sel.Images, addImages: updated));
        sel.Images = updated;
        ShowSelectionMenu();
    }

    public void BeginCrop()
    {
        if (_selection is not { Images.Count: 1, Strokes.Count: 0 } sel || sel.Images[0].Locked) return;
        sel.Cropping = true;
        sel.CropBounds = sel.Images[0].Bounds;
        if (ActiveTool != ToolKind.Lasso) { ActiveTool = ToolKind.Lasso; ToolChanged?.Invoke(); }
        ShowSelectionMenu();
        Surface.InvalidateWet();
    }

    private void UpdateCrop(Selection sel, int handle, Vector2 p)
    {
        var img = sel.Images[0];
        var full = FullImageRect(img);
        var b = sel.CropBounds;
        float l = b.Left, t = b.Top, r = b.Right, btm = b.Bottom;
        if (handle is 0 or 2) l = Math.Clamp(p.X, full.Left, r - 5); else r = Math.Clamp(p.X, l + 5, full.Right);
        if (handle is 0 or 1) t = Math.Clamp(p.Y, full.Top, btm - 5); else btm = Math.Clamp(p.Y, t + 5, full.Bottom);
        sel.CropBounds = RectF.FromLTRB(l, t, r, btm);
    }

    private static RectF FullImageRect(ImageObject img)
    {
        float fw = img.Bounds.Width / img.Crop.Width, fh = img.Bounds.Height / img.Crop.Height;
        return new RectF(img.Bounds.X - img.Crop.X * fw, img.Bounds.Y - img.Crop.Y * fh, fw, fh);
    }

    public void CommitCrop()
    {
        if (_selection is not { Cropping: true } sel) return;
        sel.Cropping = false;
        var img = sel.Images[0];
        var full = FullImageRect(img);
        var b = sel.CropBounds;
        var crop = new RectF((b.X - full.X) / full.Width, (b.Y - full.Y) / full.Height, b.Width / full.Width, b.Height / full.Height);
        if (crop != img.Crop)
        {
            var updated = img with { Bounds = b, Crop = crop };
            Undo.Execute(new ReplaceContentCommand("Crop image", sel.Page, removeImages: new[] { img }, addImages: new[] { updated }));
            sel.Images[0] = updated;
        }
        ShowSelectionMenu();
        Surface.InvalidateWet();
    }

    private void ClearSelectionState()
    {
        Renderer.HiddenStrokes.Clear();
        Renderer.HiddenImages.Clear();
        Renderer.HiddenPage = null;
        Surface.HideSelectionMenu();
        SelectionChanged?.Invoke();
        Surface.InvalidateWet();
        Surface.InvalidateDry();
    }

    // ---- Pages & images ----------------------------------------------------------------------

    public void AddPage(int? index = null)
    {
        int at = index ?? CurrentPageIndex + 1;
        Undo.Execute(new InsertPageCommand(at, Doc.CreateBlankPage()));
        GoToPage(at);
    }

    public void PerformUndo() { ClearSelection(); Undo.Undo(); Renderer.InvalidateAll(); Surface.InvalidateDry(); }
    public void PerformRedo() { ClearSelection(); Undo.Redo(); Renderer.InvalidateAll(); Surface.InvalidateDry(); }

    /// <summary>
    /// Inserts an image (screenshot, clipboard or file). The image is stored inside the note
    /// before it is referenced, so a crash can never leave a dangling reference.
    /// </summary>
    public async Task<ImageObject> InsertImageAsync(byte[] data, string mime, int pixelWidth, int pixelHeight,
        bool locked, ScreenshotLayout layout, Page? targetPage = null)
    {
        var file = Session.File ?? throw new InvalidOperationException("Images can only be inserted into notebooks.");
        var assetId = await Task.Run(() => file.PutAsset(data, mime, pixelWidth, pixelHeight));
        var page = targetPage ?? Doc.Pages[CurrentPageIndex];
        float aspect = pixelWidth / (float)Math.Max(1, pixelHeight);
        var cmds = new List<IDocumentCommand>();
        RectF bounds;
        if (layout == ScreenshotLayout.MatchScreenshot)
        {
            // Annotation layout: a page with the screenshot's aspect ratio, image edge to edge.
            float w = MathF.Max(page.Size.Width, page.Size.Height);
            var size = new SizeMm(w, w / aspect);
            if (page.Size != size) cmds.Add(new ResizePageCommand(page, size));
            bounds = new RectF(0, 0, size.Width, size.Height);
        }
        else
        {
            const float margin = 12f;
            var area = new RectF(margin, margin, page.Size.Width - 2 * margin, page.Size.Height - 2 * margin);
            // Prefer the upper part of the page so there is room to write underneath.
            bounds = area.FitAspect(aspect);
            bounds = bounds with { Y = margin };
        }
        var img = new ImageObject { AssetId = assetId, Bounds = bounds, Locked = locked, PixelWidth = pixelWidth, PixelHeight = pixelHeight };
        cmds.Add(new ReplaceContentCommand("Insert image", page, addImages: new[] { img }));
        Undo.Execute(cmds.Count == 1 ? cmds[0] : new CompositeCommand("Insert image", cmds));
        GoToPage(Doc.IndexOf(page));
        return img;
    }

    // ---- Wet layer -------------------------------------------------------------------------

    /// <summary>Draws in-progress work in screen DIPs. Runs for every pointer frame: keep it cheap.</summary>
    internal void DrawWet(CanvasDrawingSession ds, CanvasDevice device)
    {
        var v = Renderer.Viewport;
        var w2s = v.WorldToScreenMatrix;

        foreach (var (stroke, pageToWorld) in _handoff)
        {
            ds.Transform = pageToWorld * w2s;
            StrokeRenderer.Draw(ds, device, stroke);
        }

        foreach (var g in _active.Values)
        {
            var pageToScreen = Matrix3x2.CreateTranslation(g.PageWorld.TopLeft) * w2s;
            switch (g.Kind)
            {
                case GestureKind.Ink:
                {
                    var clip = v.WorldToScreen(g.PageWorld);
                    using (ds.CreateLayer(1f, new Windows.Foundation.Rect(clip.X, clip.Y, clip.Width, clip.Height)))
                    {
                        ds.Transform = pageToScreen;
                        StrokeRenderer.DrawLive(ds, device, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(g.Points), g.Style, g.SawPressure || g.Device == PointerKind.Pen);
                    }
                    break;
                }
                case GestureKind.Lasso when g.Lasso.Count > 1:
                {
                    ds.Transform = Matrix3x2.Identity;
                    var pts = g.Lasso.Select(p => v.WorldToScreen(p + g.PageWorld.TopLeft)).ToArray();
                    using var geo = Microsoft.Graphics.Canvas.Geometry.CanvasGeometry.CreatePolygon(device, pts);
                    ds.FillGeometry(geo, Windows.UI.Color.FromArgb(18, 47, 98, 240));
                    var style = new Microsoft.Graphics.Canvas.Geometry.CanvasStrokeStyle { DashStyle = Microsoft.Graphics.Canvas.Geometry.CanvasDashStyle.Dash };
                    ds.DrawGeometry(geo, Theme.Accent, 1.5f, style);
                    break;
                }
            }
        }

        if (_selection is { } sel)
        {
            int idx = Doc.IndexOf(sel.Page);
            if (idx >= 0)
            {
                var pageWorld = Renderer.Layout.PageRects[idx];
                var pageToScreen = Matrix3x2.CreateTranslation(pageWorld.TopLeft) * w2s;
                if (sel.Transform != Matrix3x2.Identity || Renderer.HiddenPage == sel.Page.Id)
                {
                    ds.Transform = sel.Transform * pageToScreen;
                    foreach (var im in sel.Images) PagePainter.DrawImage(ds, device, im, ImageCacheRef);
                    foreach (var s in sel.Strokes) StrokeRenderer.Draw(ds, device, s);
                }
                ds.Transform = Matrix3x2.Identity;
                var r = SelectionScreenBounds(sel);
                if (sel.Cropping)
                {
                    var img = sel.Images[0];
                    var full = v.WorldToScreen(FullImageRect(img).Offset(pageWorld.X, pageWorld.Y));
                    ds.FillRectangle(full.X, full.Y, full.Width, full.Height, Windows.UI.Color.FromArgb(90, 0, 0, 0));
                }
                var dash = new Microsoft.Graphics.Canvas.Geometry.CanvasStrokeStyle { DashStyle = Microsoft.Graphics.Canvas.Geometry.CanvasDashStyle.Dash };
                ds.DrawRectangle(r.X - 4, r.Y - 4, r.Width + 8, r.Height + 8, Theme.Accent, 1.5f, sel.Cropping ? null : dash);
                bool locked = sel.Images.Any(i => i.Locked);
                if (!locked)
                {
                    float hr = Router.Settings.TouchDraws ? 11 : 7;
                    foreach (var c in new[] { new Vector2(r.Left - 4, r.Top - 4), new Vector2(r.Right + 4, r.Top - 4), new Vector2(r.Left - 4, r.Bottom + 4), new Vector2(r.Right + 4, r.Bottom + 4) })
                    {
                        ds.FillCircle(c, hr, Windows.UI.Color.FromArgb(255, 255, 255, 255));
                        ds.DrawCircle(c, hr, Theme.Accent, 2f);
                    }
                }
            }
        }

        ExtraWetDraw?.Invoke(ds, Renderer);
        ds.Transform = Matrix3x2.Identity;

        if (_hover is { } h && (_hoverEraser || ActiveTool == ToolKind.AreaEraser))
        {
            ds.Transform = Matrix3x2.Identity;
            float r = ActiveTool == ToolKind.AreaEraser || Prefs.LastEraser == ToolKind.AreaEraser ? Prefs.EraserSizeMm / 2 * v.Scale : 8;
            ds.DrawCircle(h, r, Windows.UI.Color.FromArgb(160, 80, 80, 80), 1f);
        }
        ds.Transform = Matrix3x2.Identity;
    }

    internal ImageCache? ImageCacheRef { get; set; }
}
