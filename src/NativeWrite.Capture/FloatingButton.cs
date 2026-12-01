using System.Runtime.InteropServices;
using NativeWrite.Ipc;
using static NativeWrite.Capture.Native;

namespace NativeWrite.Capture;

/// <summary>
/// A small round capture button that floats above everything — including full-screen PowerPoint
/// slide shows — so a screenshot can be taken with the pen without leaving the show.
///   • tap: capture (the button itself is excluded from screenshots)
///   • drag: move it anywhere; it stays inside the screen and remembers its place
///   • right-click / pen press-and-hold: capture options, hide
/// It never takes focus (WS_EX_NOACTIVATE), so the slide show keeps the keyboard and presenter remote.
/// </summary>
internal static unsafe class FloatingButton
{
    public const string WindowClass = "NativeWriteCaptureButton";
    private const int SizeDip = 56;
    private const int DragThresholdPx = 6;

    private static nint _hwnd;
    private static bool _registered, _excluded, _pressed, _dragging;
    private static POINT _downCursor, _downWindow;
    private static int _sizePx;
    private static Action? _onCapture;
    private static Action<POINT>? _onMenu;

    public static bool IsVisible => _hwnd != 0;

    public static void Show(Action onCapture, Action<POINT> onMenu)
    {
        _onCapture = onCapture;
        _onMenu = onMenu;
        if (_hwnd != 0) return;
        if (!_registered)
        {
            fixed (char* cls = WindowClass)
            {
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = GetModuleHandle(0),
                    lpszClassName = cls, hCursor = LoadCursor(0, IDC_HAND),
                };
                RegisterClassEx(ref wc);
            }
            _registered = true;
        }
        var state = CaptureButtonState.Load();
        _hwnd = CreateWindowEx(WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, WindowClass, "NativeWrite capture button",
            WS_POPUP, 0, 0, 1, 1, 0, 0, GetModuleHandle(0), 0);
        if (_hwnd == 0) return;
        // Documented (Windows 10 2004+): keep the button out of every screenshot, ours included.
        _excluded = SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE);
        var pos = state.X is int x && state.Y is int y ? new POINT { X = x, Y = y } : DefaultPosition();
        _sizePx = Scale(SizeDip, DpiAt(pos));
        pos = KeepOnScreen(pos);
        Render(pos);
        ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
        BringToTop();
    }

    public static void Hide()
    {
        if (_hwnd == 0) return;
        DestroyWindow(_hwnd);
        _hwnd = 0;
    }

    /// <summary>Re-asserts topmost (another topmost window, e.g. a new slide show, may have come above).</summary>
    public static void BringToTop()
    {
        if (_hwnd != 0) SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    /// <summary>Hides the button around a capture when Windows can't exclude it (older builds).</summary>
    public static IDisposable HiddenForCapture()
    {
        if (_hwnd == 0 || _excluded) return Nothing.Instance;
        ShowWindow(_hwnd, SW_HIDE);
        DwmFlush();
        return new Restore();
    }

    private sealed class Nothing : IDisposable { public static readonly Nothing Instance = new(); public void Dispose() { } }
    private sealed class Restore : IDisposable { public void Dispose() { if (_hwnd != 0) ShowWindow(_hwnd, SW_SHOWNOACTIVATE); } }

    // ---- Placement ---------------------------------------------------------------------------

    private static POINT DefaultPosition()
    {
        // Right edge, just above the middle of the primary display's work area.
        var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        GetMonitorInfo(MonitorFromPoint(new POINT(), MONITOR_DEFAULTTONEAREST), ref mi);
        int size = Scale(SizeDip, DpiOf(MonitorFromPoint(new POINT(), MONITOR_DEFAULTTONEAREST)));
        return new POINT { X = mi.rcWork.Right - size - Scale(16, 96), Y = mi.rcWork.Top + (mi.rcWork.Bottom - mi.rcWork.Top) * 2 / 5 };
    }

    private static POINT KeepOnScreen(POINT p)
    {
        var centre = new POINT { X = p.X + _sizePx / 2, Y = p.Y + _sizePx / 2 };
        var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        GetMonitorInfo(MonitorFromPoint(centre, MONITOR_DEFAULTTONEAREST), ref mi);
        var r = mi.rcMonitor; // full monitor, so it also works over full-screen shows
        p.X = Math.Clamp(p.X, r.Left, r.Right - _sizePx);
        p.Y = Math.Clamp(p.Y, r.Top, r.Bottom - _sizePx);
        return p;
    }

    private static uint DpiAt(POINT p) => DpiOf(MonitorFromPoint(p, MONITOR_DEFAULTTONEAREST));
    private static uint DpiOf(nint monitor) => GetDpiForMonitor(monitor, 0, out uint dx, out _) == 0 && dx > 0 ? dx : 96;
    private static int Scale(int dip, uint dpi) => (int)MathF.Round(dip * dpi / 96f);

    // ---- Drawing -----------------------------------------------------------------------------

    /// <summary>Draws the button (accent disc, soft shadow, white camera glyph) and places it at <paramref name="pos"/>.</summary>
    private static void Render(POINT pos)
    {
        int n = _sizePx;
        nint screen = GetDC(0);
        nint mem = CreateCompatibleDC(screen);
        var bi = new BITMAPINFOHEADER { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = n, biHeight = -n, biPlanes = 1, biBitCount = 32 };
        nint dib = CreateDIBSection(screen, bi, 0, out nint bitsPtr, 0, 0);
        nint old = SelectObject(mem, dib);
        try
        {
            var px = new Span<uint>((void*)bitsPtr, n * n);
            float c = (n - 1) / 2f, k = n / 56f;             // geometry designed on a 56-unit grid
            float discR = 22 * k, shadowR = 27 * k;
            // Pressed: slightly darker accent.
            (float r, float g, float b) accent = _pressed ? (0.13f, 0.30f, 0.80f) : (0.18f, 0.38f, 0.94f);
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = x - c, dy = y - c - 1.2f * k;          // shadow sits a little lower
                float dShadow = MathF.Sqrt(dx * dx + dy * dy);
                float shadowA = Math.Clamp((shadowR - dShadow) / (shadowR - discR + 1e-3f), 0, 1);
                shadowA = shadowA * shadowA * 0.28f;

                float ux = x - c, uy = y - c;
                float d = MathF.Sqrt(ux * ux + uy * uy);
                float discA = Math.Clamp(discR - d + 0.5f, 0, 1) * 0.94f;
                float glyphA = Camera(ux / k, uy / k, 1 / k);

                // Composite (premultiplied): shadow, then disc, then white glyph.
                float a = shadowA, cr = 0, cg = 0, cb = 0;
                cr = accent.r * discA + cr * (1 - discA); cg = accent.g * discA + cg * (1 - discA); cb = accent.b * discA + cb * (1 - discA);
                a = discA + a * (1 - discA);
                float gA = glyphA * discA / 0.94f;
                cr = gA + cr * (1 - gA); cg = gA + cg * (1 - gA); cb = gA + cb * (1 - gA);
                a = gA + a * (1 - gA);
                px[y * n + x] = ((uint)(a * 255) << 24) | ((uint)(cr * 255) << 16) | ((uint)(cg * 255) << 8) | (uint)(cb * 255);
            }
            var dst = pos; var size = new SIZE { cx = n, cy = n }; var src = new POINT();
            var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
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

    /// <summary>Coverage (0..1) of a simple camera glyph centred at the origin, in 56-unit space.</summary>
    private static float Camera(float x, float y, float aa)
    {
        float edge(float sd) => Math.Clamp(0.5f - sd / Math.Max(aa, 0.5f), 0, 1);
        // Body: rounded rectangle 24×16, radius 3.5, centred slightly low.
        float bx = MathF.Abs(x) - 12 + 3.5f, by = MathF.Abs(y - 1.5f) - 8 + 3.5f;
        float body = MathF.Sqrt(MathF.Max(bx, 0) * MathF.Max(bx, 0) + MathF.Max(by, 0) * MathF.Max(by, 0)) + MathF.Min(MathF.Max(bx, by), 0) - 3.5f;
        // Viewfinder bump on top.
        float tx = MathF.Abs(x) - 4.5f, ty = MathF.Abs(y + 7.5f) - 2.5f;
        float top = MathF.Max(tx, ty);
        float shape = MathF.Min(body, top);
        // Lens: ring cut out of the body (outer r 5.5, inner r 3.2).
        float lens = MathF.Sqrt(x * x + (y - 1.5f) * (y - 1.5f));
        float ring = MathF.Abs(lens - 4.4f) - 1.0f;   // white ring
        float hole = 5.4f - lens;                     // cut-out around the ring
        float cut = MathF.Max(shape, hole);           // body minus lens area
        return Math.Max(edge(cut), edge(MathF.Max(ring, shape)));
    }

    // ---- Input -------------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            switch (msg)
            {
                case WM_MOUSEACTIVATE:
                    return MA_NOACTIVATE; // never steal focus from the slide show
                case WM_LBUTTONDOWN:
                {
                    GetCursorPos(out _downCursor);
                    GetWindowRect(hwnd, out var r);
                    _downWindow = new POINT { X = r.Left, Y = r.Top };
                    _pressed = true; _dragging = false;
                    SetCapture(hwnd);
                    Render(_downWindow);
                    return 0;
                }
                case WM_MOUSEMOVE when _pressed:
                {
                    GetCursorPos(out var p);
                    int mx = p.X - _downCursor.X, my = p.Y - _downCursor.Y;
                    if (!_dragging && mx * mx + my * my > DragThresholdPx * DragThresholdPx) _dragging = true;
                    if (_dragging)
                        SetWindowPos(hwnd, HWND_TOPMOST, _downWindow.X + mx, _downWindow.Y + my, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
                    return 0;
                }
                case WM_LBUTTONUP when _pressed:
                {
                    _pressed = false;
                    ReleaseCapture();
                    GetWindowRect(hwnd, out var r);
                    var pos = new POINT { X = r.Left, Y = r.Top };
                    if (_dragging)
                    {
                        _sizePx = Scale(SizeDip, DpiAt(new POINT { X = pos.X + _sizePx / 2, Y = pos.Y + _sizePx / 2 }));
                        pos = KeepOnScreen(pos);
                        new CaptureButtonState(true, pos.X, pos.Y).Save();
                        Render(pos);
                    }
                    else
                    {
                        Render(pos);
                        _onCapture?.Invoke();
                    }
                    _dragging = false;
                    return 0;
                }
                case WM_RBUTTONUP:
                {
                    GetCursorPos(out var p);
                    _onMenu?.Invoke(p);
                    return 0;
                }
                case WM_DPICHANGED:
                case WM_DISPLAYCHANGE:
                {
                    GetWindowRect(hwnd, out var r);
                    var pos = new POINT { X = r.Left, Y = r.Top };
                    _sizePx = Scale(SizeDip, DpiAt(pos));
                    Render(KeepOnScreen(pos));
                    return 0;
                }
            }
        }
        catch (Exception ex) { Program.Trace("Capture button error: " + ex); }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }
}
