using System.Diagnostics;
using System.Net.Sockets;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Graphics.Canvas;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using NativeWrite.App.Controls;
using NativeWrite.App.Rendering;
using NativeWrite.App.Services;
using NativeWrite.App.Shell;
using NativeWrite.Core.Document;
using NativeWrite.Core.Ink;
using NativeWrite.Present.Annotations;
using NativeWrite.Present.Providers;
using static NativeWrite.App.Platform.OverlayNative;

using Page = NativeWrite.Core.Document.Page;
using RectF = NativeWrite.Core.Geometry.RectF;

namespace NativeWrite.App.Presenter;

/// <summary>Controls a slide show running in another application.</summary>
internal interface IExternalShowController : IDisposable
{
    /// <summary>The engine's slide-show window (overlay target).</summary>
    nint ShowWindow { get; }
    /// <summary>Current slide (0-based) as reported by the engine, or our own count when it can't report.</summary>
    int CurrentSlide { get; }
    bool IsRunning { get; }
    void Next();
    void Previous();
    void End();
}

/// <summary>
/// Plays a presentation in PowerPoint, DeckCraft, LibreOffice or OpenOffice and keeps NativeWrite's
/// handwriting in a transparent overlay that follows the show window, with a small control bar.
/// The presentation keeps its native animations, video and transitions; ink is stored per slide.
/// </summary>
internal static class ExternalShow
{
    public static async Task<string?> StartAsync(IShell shell, ProviderInfo provider, string path, int fromSlide, SlideAnnotations annotations, PresentationView owner)
    {
        IExternalShowController? c = null;
        try
        {
            c = provider.Kind switch
            {
                ProviderKind.PowerPoint => await PowerPointShow.StartAsync(path, fromSlide),
                ProviderKind.DeckCraftApp => await DeckCraftAppShow.StartAsync(provider.Path!, path, fromSlide),
                ProviderKind.LibreOffice or ProviderKind.OpenOffice => await OfficeShow.StartAsync(provider.Path!, path, provider.Kind == ProviderKind.OpenOffice),
                _ => null,
            };
        }
        catch (Exception ex)
        {
            c?.Dispose();
            Log.Error($"{provider.Name} slide show failed", ex);
            return ex.Message;
        }
        if (c is null || c.ShowWindow == 0) { c?.Dispose(); return "its slide-show window did not appear"; }
        var session = new ExternalShowSession(shell, c, annotations, owner, provider.Name);
        session.Start();
        return null;
    }
}

/// <summary>Overlay + control bar for one external show.</summary>
internal sealed class ExternalShowSession
{
    private readonly IExternalShowController _show;
    private readonly SlideAnnotations _ann;
    private readonly PresentationView _owner;
    private readonly IShell _shell;
    private readonly InkOverlayWindow _overlay;
    private readonly ExternalShowBar _bar;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _follow;
    private int _slide = -1;

    public ExternalShowSession(IShell shell, IExternalShowController show, SlideAnnotations ann, PresentationView owner, string engineName)
    {
        _shell = shell;
        _show = show;
        _ann = ann;
        _owner = owner;
        _overlay = new InkOverlayWindow(shell.Prefs);
        _bar = new ExternalShowBar(this, engineName, shell);
        _follow = owner.DispatcherQueue.CreateTimer();
        _follow.Interval = TimeSpan.FromMilliseconds(200);
        _follow.Tick += (_, _) => Follow();
    }

    public InkOverlayWindow Overlay => _overlay;

    public void Start()
    {
        _overlay.Create();
        _bar.Activate();
        Follow();
        _follow.Start();
    }

    private void Follow()
    {
        if (!_show.IsRunning || !IsWindow(_show.ShowWindow)) { Stop(); return; }
        GetWindowRect(_show.ShowWindow, out var r);
        _overlay.Place(r);
        int slide = _show.CurrentSlide;
        if (slide != _slide)
        {
            _slide = slide;
            var ids = _owner.Engine.State.SlideIds;
            var page = slide >= 0 && slide < ids.Count ? _ann.PageFor(ids[slide]) : null;
            _overlay.ShowPage(page, _ann.Layer);
            _bar.SetSlide(slide + 1, ids.Count);
        }
    }

    public void Next() { _show.Next(); Follow(); }
    public void Previous() { _show.Previous(); Follow(); }
    public void SetAnnotate(bool on) => _overlay.ClickThrough = !on;

    public void Stop()
    {
        _follow.Stop();
        try { _show.End(); } catch { }
        _show.Dispose();
        _overlay.Dispose();
        _bar.Close();
        if (_ann.HasInk) _owner.Toast("Slide-show ink is kept for this session; present again or use the built-in show to save it.");
    }
}

/// <summary>
/// A transparent, topmost, non-activating layered window over the show. Pen/mouse/touch strokes
/// are captured with WM_POINTER (pressure and eraser from GetPointerPenInfo), stored in the slide's
/// annotation page (slide millimetres) and rendered with Win2D into a premultiplied bitmap that
/// UpdateLayeredWindow composites above the show. Click-through in interact mode.
/// </summary>
internal sealed unsafe class InkOverlayWindow : IDisposable
{
    private static InkOverlayWindow? _instance;
    private static bool _registered;
    private readonly NativeWrite.Core.Settings.AppPreferences _prefs;
    private nint _hwnd;
    private RECT _rect;
    private Page? _page;
    private NoteDocument? _layer;
    private readonly List<InkPoint> _live = new();
    private bool _liveEraser;
    private uint? _pointer;
    private CanvasRenderTarget? _target;
    private bool _clickThrough;

    public InkOverlayWindow(NativeWrite.Core.Settings.AppPreferences prefs) => _prefs = prefs;

    public ToolKind Tool { get; set; } = ToolKind.Ballpoint;
    public ArgbColor? Color { get; set; }

    public bool ClickThrough
    {
        get => _clickThrough;
        set
        {
            _clickThrough = value;
            if (_hwnd == 0) return;
            var ex = (long)GetWindowLongPtr(_hwnd, GWL_EXSTYLE);
            ex = value ? ex | WS_EX_TRANSPARENT : ex & ~(long)WS_EX_TRANSPARENT;
            SetWindowLongPtr(_hwnd, GWL_EXSTYLE, (nint)ex);
        }
    }

    public void Create()
    {
        _instance = this;
        if (!_registered)
        {
            fixed (char* cls = "NativeWriteInkOverlay")
            {
                var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = GetModuleHandle(0), lpszClassName = cls };
                RegisterClassEx(ref wc);
            }
            _registered = true;
        }
        _hwnd = CreateWindowEx(WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, "NativeWriteInkOverlay", "NativeWrite ink", WS_POPUP | WS_VISIBLE, 0, 0, 10, 10, 0, 0, GetModuleHandle(0), 0);
    }

    public void Place(RECT r)
    {
        if (_hwnd == 0) return;
        bool changed = r.Left != _rect.Left || r.Top != _rect.Top || r.Right != _rect.Right || r.Bottom != _rect.Bottom;
        _rect = r;
        SetWindowPos(_hwnd, HWND_TOPMOST, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        if (changed) Redraw();
    }

    public void ShowPage(Page? page, NoteDocument layer)
    {
        _page = page;
        _layer = layer;
        Redraw();
    }

    public void ClearPage()
    {
        if (_page is null || _layer is null || _page.Strokes.IsEmpty) return;
        new ReplaceContentCommand("Clear", _page, removeStrokes: _page.Strokes.ToList()).Do(_layer);
        Redraw();
    }

    // Slide fills the show window, letterboxed to its aspect ratio.
    private (float Scale, Vector2 Offset) Map()
    {
        float w = _rect.Right - _rect.Left, h = _rect.Bottom - _rect.Top;
        if (_page is null || w < 1 || h < 1) return (1, Vector2.Zero);
        float k = MathF.Min(w / _page.Size.Width, h / _page.Size.Height);
        return (k, new Vector2((w - _page.Size.Width * k) / 2, (h - _page.Size.Height * k) / 2));
    }

    private void OnPointer(uint msg, nint wParam)
    {
        uint id = PointerId(wParam);
        if (!GetPointerInfo(id, out var info) || _page is null || _layer is null) return;
        float pressure = float.NaN; bool eraser = false;
        if (info.pointerType == PT_PEN && GetPointerPenInfo(id, out var pen))
        {
            pressure = pen.pressure / 1024f;
            eraser = (pen.penFlags & (PEN_FLAG_ERASER | PEN_FLAG_INVERTED)) != 0;
        }
        if (info.pointerType == PT_TOUCH && _prefs.FingerDrawing != true) return; // fingers don't write unless enabled
        var (k, off) = Map();
        var p = (new Vector2(info.ptPixelLocation.X - _rect.Left, info.ptPixelLocation.Y - _rect.Top) - off) / k;
        var sample = new InkPoint(p.X, p.Y, float.IsNaN(pressure) ? InkPoint.NominalPressure : pressure, 0, 0, info.dwTime);
        switch (msg)
        {
            case WM_POINTERDOWN:
                _pointer = id; _live.Clear(); _liveEraser = eraser || Tool.IsEraser(); _live.Add(sample);
                break;
            case WM_POINTERUPDATE when _pointer == id:
                _live.Add(sample);
                if (_liveEraser) EraseAt(sample.Position);
                break;
            case WM_POINTERUP when _pointer == id:
                _pointer = null;
                if (!_liveEraser && _live.Count > 0)
                {
                    var tool = Tool.IsInkTool() ? Tool : ToolKind.Ballpoint;
                    var style = _prefs.StyleFor(tool);
                    if (Color is { } c) style = style with { Color = c };
                    var stroke = new Stroke(style, _live.ToArray(), !float.IsNaN(pressure));
                    new ReplaceContentCommand("Ink", _page, addStrokes: new[] { stroke }).Do(_layer);
                }
                _live.Clear();
                break;
        }
        Redraw();
    }

    private void EraseAt(Vector2 p)
    {
        var hits = _page!.Strokes.Where(s => InkHitTesting.HitsStroke(s, p, 2f)).ToList();
        if (hits.Count > 0) new ReplaceContentCommand("Erase", _page, removeStrokes: hits).Do(_layer!);
    }

    private void Redraw()
    {
        int w = _rect.Right - _rect.Left, h = _rect.Bottom - _rect.Top;
        if (_hwnd == 0 || w < 1 || h < 1) return;
        var device = CanvasDevice.GetSharedDevice();
        if (_target is null || _target.SizeInPixels.Width != w || _target.SizeInPixels.Height != h)
        {
            _target?.Dispose();
            _target = new CanvasRenderTarget(device, w, h, 96);
        }
        using (var ds = _target.CreateDrawingSession())
        {
            ds.Clear(Colors.Transparent);
            if (_page is not null)
            {
                var (k, off) = Map();
                ds.Transform = Matrix3x2.CreateScale(k) * Matrix3x2.CreateTranslation(off);
                // A nearly invisible fill keeps the whole slide hit-testable for the pen.
                ds.FillRectangle(0, 0, _page.Size.Width, _page.Size.Height, Windows.UI.Color.FromArgb(1, 0, 0, 0));
                foreach (var s in _page.Strokes) StrokeRenderer.Draw(ds, device, s);
                if (_live.Count > 0 && !_liveEraser)
                {
                    var tool = Tool.IsInkTool() ? Tool : ToolKind.Ballpoint;
                    var style = _prefs.StyleFor(tool);
                    if (Color is { } c) style = style with { Color = c };
                    StrokeRenderer.DrawLive(ds, device, CollectionsMarshal.AsSpan(_live), style, true);
                }
            }
        }
        var bytes = _target.GetPixelBytes(); // premultiplied BGRA
        Present(bytes, w, h);
    }

    private void Present(byte[] bgra, int w, int h)
    {
        nint screen = GetDC(0);
        nint mem = CreateCompatibleDC(screen);
        var bi = new BITMAPINFOHEADER { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        nint dib = CreateDIBSection(screen, bi, 0, out nint bits, 0, 0);
        nint old = SelectObject(mem, dib);
        try
        {
            Marshal.Copy(bgra, 0, bits, Math.Min(bgra.Length, w * h * 4));
            var dst = new POINT { X = _rect.Left, Y = _rect.Top };
            var size = new SIZE { cx = w, cy = h };
            var src = new POINT();
            var blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
            UpdateLayeredWindow(_hwnd, screen, ref dst, ref size, mem, ref src, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            SelectObject(mem, old);
            DeleteObject(dib);
            DeleteDC(mem);
            ReleaseDC(0, screen);
        }
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint msg, nint w, nint l)
    {
        try
        {
            switch (msg)
            {
                case WM_MOUSEACTIVATE: return MA_NOACTIVATE;
                case WM_POINTERDOWN or WM_POINTERUPDATE or WM_POINTERUP:
                    _instance?.OnPointer(msg, w);
                    return 0;
            }
        }
        catch (Exception ex) { Log.Error("Overlay input failed", ex); }
        return DefWindowProc(hwnd, msg, w, l);
    }

    public void Dispose()
    {
        if (_hwnd != 0) DestroyWindow(_hwnd);
        _hwnd = 0;
        _target?.Dispose();
        if (_instance == this) _instance = null;
    }
}

/// <summary>Small always-on-top bar for external shows: navigation, annotate/interact, pens, clear, end.</summary>
internal sealed class ExternalShowBar : Window
{
    private readonly TextBlock _counter = Theme.Text("", 14, color: Theme.TextSecondary);

    public ExternalShowBar(ExternalShowSession session, string engineName, IShell shell)
    {
        Title = $"NativeWrite — {engineName}";
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Padding = new Thickness(8), Background = new SolidColorBrush(Theme.Surface) };
        void B(string glyph, string name, Action a) { var b = new ToolButton(glyph, name, 44, 18); b.Click += (_, _) => a(); row.Children.Add(b); }
        B(Glyphs.Left, "Previous", session.Previous);
        row.Children.Add(_counter);
        _counter.VerticalAlignment = VerticalAlignment.Center;
        B(Glyphs.Right, "Next", session.Next);
        var annotate = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Content = Theme.Glyph(Glyphs.Pen, 16), IsChecked = true };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(annotate, "Annotate (off = interact with the slide)");
        annotate.Click += (_, _) => session.SetAnnotate(annotate.IsChecked == true);
        row.Children.Add(annotate);
        B(Glyphs.Pen, "Pen", () => session.Overlay.Tool = shell.Prefs.LastPenTool);
        B(Glyphs.Highlighter, "Highlighter", () => session.Overlay.Tool = ToolKind.Highlighter);
        B(Glyphs.Eraser, "Eraser", () => session.Overlay.Tool = ToolKind.StrokeEraser);
        foreach (var hex in new[] { 0xE5383B, 0x2463EB, 0x1A1A1A })
        {
            var c = ArgbColor.FromRgb((uint)hex);
            var sw = new ColorSwatch(c.ToColor(), $"#{hex:X6}", 36);
            sw.Click += (_, _) => session.Overlay.Color = c;
            row.Children.Add(sw);
        }
        B("", "Clear this slide's ink", session.Overlay.ClearPage);
        B(Glyphs.Close, "End show", session.Stop);
        Content = row;
        if (AppWindow.Presenter is OverlappedPresenter op) { op.IsAlwaysOnTop = true; op.IsResizable = false; op.IsMaximizable = false; op.SetBorderAndTitleBar(true, false); }
        AppWindow.Resize(new Windows.Graphics.SizeInt32(760, 72));
        var wa = DisplayArea.Primary.WorkArea;
        AppWindow.Move(new Windows.Graphics.PointInt32(wa.X + (wa.Width - 760) / 2, wa.Y + wa.Height - 96));
    }

    public void SetSlide(int n, int count) => _counter.Text = $"{n} / {count}";
}

// ---- Engine controllers ------------------------------------------------------------------------

/// <summary>Microsoft PowerPoint through its documented COM object model (SlideShowSettings/SlideShowWindow).</summary>
internal sealed class PowerPointShow : IExternalShowController
{
    private dynamic? _app, _pres, _window;
    private bool _ownsApp;

    public static Task<IExternalShowController?> StartAsync(string path, int fromSlide)
    {
        var s = new PowerPointShow();
        var type = Type.GetTypeFromProgID("PowerPoint.Application") ?? throw new InvalidOperationException("PowerPoint is not registered");
        s._app = Activator.CreateInstance(type);
        s._ownsApp = true;
        // Presentations.Open(FileName, ReadOnly, Untitled, WithWindow): read-only, no editing window.
        s._pres = s._app!.Presentations.Open(path, -1, 0, 0);
        var settings = s._pres.SlideShowSettings;
        settings.StartingSlide = fromSlide + 1;
        settings.EndingSlide = s._pres.Slides.Count;
        settings.RangeType = 2; // ppShowSlideRange
        s._window = settings.Run();
        return Task.FromResult<IExternalShowController?>(s);
    }

    public nint ShowWindow { get { try { return (nint)(int)_window!.HWND; } catch { return 0; } } }
    public int CurrentSlide { get { try { return (int)_window!.View.Slide.SlideIndex - 1; } catch { return -1; } } }
    public bool IsRunning { get { try { return _window is not null && (int)_window.View.State != 5; } catch { return false; } } } // ppSlideShowDone
    public void Next() { try { _window!.View.Next(); } catch { } }
    public void Previous() { try { _window!.View.Previous(); } catch { } }
    public void End() { try { _window?.View.Exit(); } catch { } }

    public void Dispose()
    {
        try { _pres?.Close(); } catch { }
        try { if (_ownsApp && _app is not null && (int)_app.Presentations.Count == 0) _app.Quit(); } catch { }
        foreach (var o in new object?[] { _window, _pres, _app }) if (o is not null && Marshal.IsComObject(o)) Marshal.FinalReleaseComObject(o);
        _window = _pres = _app = null;
    }
}

/// <summary>A standalone DeckCraft app, driven by its documented localhost JSON control channel.</summary>
internal sealed class DeckCraftAppShow : IExternalShowController
{
    private Process? _proc;
    private TcpClient? _tcp;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private int _id, _slide;

    public static async Task<IExternalShowController?> StartAsync(string exe, string path, int fromSlide)
    {
        var s = new DeckCraftAppShow();
        int port = Random.Shared.Next(41000, 48000);
        s._proc = Process.Start(new ProcessStartInfo(exe) { ArgumentList = { "--control", port.ToString(), path }, UseShellExecute = false });
        for (int i = 0; i < 50 && s._tcp is null; i++)
        {
            await Task.Delay(200);
            try { var t = new TcpClient(); await t.ConnectAsync("127.0.0.1", port); s._tcp = t; } catch (SocketException) { }
        }
        if (s._tcp is null) throw new InvalidOperationException("DeckCraft's control channel did not start");
        var stream = s._tcp.GetStream();
        s._reader = new StreamReader(stream, Encoding.UTF8);
        s._writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        s._slide = fromSlide;
        await s.CallAsync("show.start", $$"""{"from":{{fromSlide}}}""");
        await Task.Delay(600);
        return s;
    }

    private async Task<string?> CallAsync(string method, string paramsJson)
    {
        if (_writer is null || _reader is null) return null;
        await _writer.WriteLineAsync($$"""{"id":{{++_id}},"method":"{{method}}","params":{{paramsJson}}}""");
        return await _reader.ReadLineAsync();
    }

    public nint ShowWindow => _proc is { HasExited: false } p ? FindLargestWindow((uint)p.Id) : 0;
    public int CurrentSlide => _slide;
    public bool IsRunning => _proc is { HasExited: false };
    public void Next() { _slide++; _ = CallAsync("ui.key", """{"key":"ArrowRight"}"""); }
    public void Previous() { _slide = Math.Max(0, _slide - 1); _ = CallAsync("ui.key", """{"key":"ArrowLeft"}"""); }
    public void End() { _ = CallAsync("show.end", "{}"); }

    public void Dispose()
    {
        _tcp?.Dispose();
        // We started this DeckCraft instance for the show: ask it to close like a user would.
        try { if (_proc is { HasExited: false }) _proc.CloseMainWindow(); } catch { }
        _proc?.Dispose();
    }
}

/// <summary>LibreOffice / OpenOffice Impress: documented "--show" command line, keyboard messages for navigation.</summary>
internal sealed class OfficeShow : IExternalShowController
{
    private Process? _proc;
    private nint _window;
    private int _slide;

    public static async Task<IExternalShowController?> StartAsync(string soffice, string path, bool openOffice)
    {
        var s = new OfficeShow();
        s._proc = Process.Start(new ProcessStartInfo(soffice) { ArgumentList = { openOffice ? "-show" : "--show", path }, UseShellExecute = false });
        // The show window appears after the document loads; soffice may hand off to a running instance.
        for (int i = 0; i < 60 && s._window == 0; i++)
        {
            await Task.Delay(250);
            foreach (var p in Process.GetProcessesByName("soffice.bin").Concat(Process.GetProcessesByName("soffice")))
            {
                var w = FindLargestWindow((uint)p.Id);
                if (w != 0 && GetWindowRect(w, out var r) && r.Right - r.Left > 400) { s._window = w; break; }
            }
        }
        return s;
    }

    public nint ShowWindow => _window;
    public int CurrentSlide => _slide;
    public bool IsRunning => _window != 0 && IsWindow(_window);
    public void Next() { _slide++; PostMessage(_window, WM_KEYDOWN, 0x27, 0); }     // VK_RIGHT
    public void Previous() { _slide = Math.Max(0, _slide - 1); PostMessage(_window, WM_KEYDOWN, 0x25, 0); }
    public void End() { PostMessage(_window, WM_KEYDOWN, 0x1B, 0); }                 // VK_ESCAPE
    public void Dispose() { }
}

/// <summary>Shown when no presentation engine can open or play the file.</summary>
internal static class DependencyGuide
{
    public static async Task ShowAsync(IShell shell, string? path, IReadOnlyList<string>? failures = null)
    {
        var panel = new StackPanel { Spacing = 10, MaxWidth = 520 };
        panel.Children.Add(Theme.Text(path is null ? "NativeWrite can present with any of these engines." : $"NativeWrite couldn't play “{Path.GetFileName(path)}”.", 15));
        if (failures is { Count: > 0 })
            foreach (var f in failures) { var t = Theme.Text("• " + f, 13, color: Theme.TextSecondary); t.TextWrapping = TextWrapping.Wrap; panel.Children.Add(t); }
        var info = Theme.Text("Any one of these lets NativeWrite present and annotate slides. NativeWrite's built-in engine is normally included; reinstalling NativeWrite restores it.", 13);
        info.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(info);
        foreach (var kind in new[] { ProviderKind.PowerPoint, ProviderKind.LibreOffice, ProviderKind.DeckCraftApp, ProviderKind.OpenOffice })
        {
            var url = ProviderSelector.DownloadUrl(kind);
            if (url is null) continue;
            panel.Children.Add(new HyperlinkButton { Content = $"Get {ProviderSelector.DisplayName(kind)}", NavigateUri = new Uri(url) });
        }
        var d = new ContentDialog { Title = "Presentation engines", Content = panel, CloseButtonText = "OK", XamlRoot = shell.XamlRoot };
        try { await d.ShowAsync(); } catch { }
    }
}
