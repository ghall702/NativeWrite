using System.Runtime.InteropServices;
using static NativeWrite.Capture.Native;

namespace NativeWrite.Capture;

/// <summary>
/// Full-screen overlay showing a frozen, dimmed capture of all displays; drag (mouse, pen or
/// finger) to select a region, Esc to cancel. Coordinates are physical pixels.
/// </summary>
internal static unsafe class RegionSelector
{
    private static nint _bright, _dim, _brush;
    private static RECT _virtual;
    private static POINT _start, _end;
    private static bool _dragging, _done, _cancelled;
    private static nint _hwnd;

    public static RECT? Select(byte[] bgra, RECT virtualScreen)
    {
        _virtual = virtualScreen;
        int w = virtualScreen.Width, h = virtualScreen.Height;
        var dim = new byte[bgra.Length];
        for (int i = 0; i < bgra.Length; i += 4)
        {
            dim[i] = (byte)(bgra[i] * 0.55f); dim[i + 1] = (byte)(bgra[i + 1] * 0.55f); dim[i + 2] = (byte)(bgra[i + 2] * 0.55f); dim[i + 3] = 255;
        }
        _bright = MakeBitmap(bgra, w, h);
        _dim = MakeBitmap(dim, w, h);
        _brush = CreateSolidBrush(0x00F0622F); // accent (BGR)
        _dragging = _done = _cancelled = false;

        fixed (char* cls = "NativeWriteRegionOverlay")
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = GetModuleHandle(0),
                lpszClassName = cls, hCursor = LoadCursor(0, IDC_CROSS),
            };
            RegisterClassEx(ref wc);
        }
        _hwnd = CreateWindowEx(WS_EX_TOPMOST | WS_EX_TOOLWINDOW, "NativeWriteRegionOverlay", "Select a region", WS_POPUP | WS_VISIBLE,
            virtualScreen.Left, virtualScreen.Top, w, h, 0, 0, GetModuleHandle(0), 0);
        SetForegroundWindow(_hwnd);
        SetFocus(_hwnd);

        while (!_done && GetMessage(out var msg, 0, 0, 0) > 0)
        {
            TranslateMessage(msg);
            DispatchMessage(msg);
        }
        DestroyWindow(_hwnd);
        DeleteObject(_bright); DeleteObject(_dim); DeleteObject(_brush);
        if (_cancelled) return null;
        var r = Normalized();
        if (r.Width < 8 || r.Height < 8) return null;
        return new RECT { Left = r.Left + _virtual.Left, Top = r.Top + _virtual.Top, Right = r.Right + _virtual.Left, Bottom = r.Bottom + _virtual.Top };
    }

    private static RECT Normalized() => new()
    {
        Left = Math.Min(_start.X, _end.X), Top = Math.Min(_start.Y, _end.Y), Right = Math.Max(_start.X, _end.X), Bottom = Math.Max(_start.Y, _end.Y),
    };

    private static nint MakeBitmap(byte[] bgra, int w, int h)
    {
        nint screen = GetDC(0);
        var bi = new BITMAPINFOHEADER { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        nint dib = CreateDIBSection(screen, bi, 0, out nint bits, 0, 0);
        Marshal.Copy(bgra, 0, bits, bgra.Length);
        ReleaseDC(0, screen);
        return dib;
    }

    private static POINT Pt(nint lParam) => new() { X = (short)(lParam & 0xFFFF), Y = (short)((lParam >> 16) & 0xFFFF) };

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_LBUTTONDOWN:
                _start = _end = Pt(lParam); _dragging = true; SetCapture(hwnd); InvalidateRect(hwnd, 0, false); return 0;
            case WM_MOUSEMOVE:
                if (_dragging) { _end = Pt(lParam); InvalidateRect(hwnd, 0, false); }
                return 0;
            case WM_LBUTTONUP:
                if (_dragging) { _end = Pt(lParam); _dragging = false; ReleaseCapture(); _done = true; }
                return 0;
            case WM_RBUTTONUP:
                _cancelled = _done = true; return 0;
            case WM_KEYDOWN:
                if (wParam == VK_ESCAPE) { _cancelled = _done = true; }
                return 0;
            case WM_ERASEBKGND:
                return 1;
            case WM_PAINT:
            {
                nint hdc = BeginPaint(hwnd, out var ps);
                int w = _virtual.Width, h = _virtual.Height;
                nint back = CreateCompatibleDC(hdc);
                nint backBmp = CreateCompatibleBitmap(hdc, w, h);
                nint oldBack = SelectObject(back, backBmp);
                nint src = CreateCompatibleDC(hdc);
                nint oldSrc = SelectObject(src, _dim);
                BitBlt(back, 0, 0, w, h, src, 0, 0, SRCCOPY);
                if (_dragging || _done)
                {
                    var r = Normalized();
                    SelectObject(src, _bright);
                    BitBlt(back, r.Left, r.Top, r.Width, r.Height, src, r.Left, r.Top, SRCCOPY);
                    FrameRect(back, r, _brush);
                    var r2 = new RECT { Left = r.Left - 1, Top = r.Top - 1, Right = r.Right + 1, Bottom = r.Bottom + 1 };
                    FrameRect(back, r2, _brush);
                }
                BitBlt(hdc, 0, 0, w, h, back, 0, 0, SRCCOPY);
                SelectObject(src, oldSrc); DeleteDC(src);
                SelectObject(back, oldBack); DeleteObject(backBmp); DeleteDC(back);
                EndPaint(hwnd, ps);
                return 0;
            }
            case WM_SETCURSOR:
                SetCursor(LoadCursor(0, IDC_CROSS)); return 1;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }
}
