using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NativeWrite.Core.Capture;
using NativeWrite.Core.Settings;
using static NativeWrite.Capture.Native;

namespace NativeWrite.Capture;

/// <summary>
/// Plays the screenshot muncher (<see cref="Munch"/>) over the captured area after a capture.
/// The screenshot was taken before this window exists and the window is excluded from capture, so
/// the monster never appears in it. Runs a short modal frame loop (~1.1 s) on the calling thread
/// while the screenshot is encoded and delivered on a worker thread; the window is topmost and
/// never takes focus, so NativeWrite opens underneath and is revealed as the monster fades.
/// Drawing is plain GDI: solid fills, one blit of the (cached, pre-scaled) screenshot and
/// AlphaBlend of small pre-rendered sprites (teeth strips, eyes, bite marks).
/// </summary>
internal static unsafe class MunchOverlay
{
    private const string WindowClass = "NativeWriteMuncher";
    private static bool _registered;
    private static byte[]? _wav;           // pinned: PlaySound(SND_MEMORY|SND_ASYNC) reads it after returning

    public static bool ShouldPlay(AppPreferences prefs)
    {
        if (!prefs.MunchAnimation) return false;
        if (prefs.ReduceMotion == true) return false;
        if (prefs.ReduceMotion is null && SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out int on, 0) && on == 0) return false;
        return true;
    }

    public static void Play(CapturedImage img, MunchColor color, bool sound)
    {
        int W = img.Width, H = img.Height;
        if (W < 64 || H < 64) return;
        var sw = Stopwatch.StartNew();
        if (!_registered)
        {
            fixed (char* cls = WindowClass)
            {
                var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = GetModuleHandle(0), lpszClassName = cls };
                RegisterClassEx(ref wc);
            }
            _registered = true;
        }
        nint hwnd = CreateWindowEx(WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, WindowClass, "NativeWrite muncher",
            WS_POPUP, img.X, img.Y, W, H, 0, 0, GetModuleHandle(0), 0);
        if (hwnd == 0) return;
        SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE); // belt and braces: never in any screenshot
        SetLayeredWindowAttributes(hwnd, 0, 0, LWA_ALPHA);

        var gdi = new List<nint>();
        nint screen = GetDC(0);
        try
        {
            var (bodyC, _, mouthC) = Munch.Palette(color);
            nint body = CreateSolidBrush(Rgb(bodyC)), mouth = CreateSolidBrush(Rgb(mouthC));
            gdi.Add(body); gdi.Add(mouth);
            var (shotDc, _) = Dib(screen, W, H, img.Bgra, gdi);
            var (back, _) = Dib(screen, W, H, null, gdi);
            var f0 = Munch.Evaluate(0, W, H);
            int jawW = (int)f0.Mouth.W, tooth = Math.Max(6, (int)f0.ToothPx);
            var upper = Munch.JawStrip(jawW, tooth, color, true, out int jawH);
            var (upDc, _) = Dib(screen, jawW, jawH, upper, gdi);
            var (loDc, _) = Dib(screen, jawW, jawH, Munch.JawStrip(jawW, tooth, color, false, out _), gdi);
            int eye = (int)(Math.Min(W, H) * 0.18f);
            var (eyeDc, _) = Dib(screen, eye, eye, Munch.Eye(eye, false, color), gdi);
            var (happyDc, _) = Dib(screen, eye, eye, Munch.Eye(eye, true, color), gdi);
            const int biteSrc = 96;
            var (biteDc, _) = Dib(screen, biteSrc, biteSrc, Munch.Bite(biteSrc, color), gdi);
            var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };

            // The screenshot only changes size a few times: keep a smoothly scaled copy per size.
            nint scaledDc = 0; int scaledW = 0, scaledH = 0;

            ShowWindow(hwnd, SW_SHOWNOACTIVATE);
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            if (sound) StartSound(color);
            Program.Trace($"Muncher ready in {sw.ElapsedMilliseconds} ms");
            var clock = Stopwatch.StartNew();
            nint wdc = GetDC(hwnd);
            try
            {
                while (true)
                {
                    double t = clock.Elapsed.TotalMilliseconds;
                    if (t >= Munch.DurationMs) break;
                    var f = Munch.Evaluate(t, W, H);
                    var full = new RECT { Right = W, Bottom = H };
                    FillRect(back, full, body);
                    FillRect(back, R(f.Mouth.X, f.Mouth.Y, f.Mouth.W, f.Mouth.H), mouth);
                    if (!f.Shot.IsEmpty)
                    {
                        int sx = (int)f.Shot.X, sy = (int)f.Shot.Y, sW = (int)f.Shot.W, sH = (int)f.Shot.H;
                        if (t < 180)
                        {
                            SetStretchBltMode(back, COLORONCOLOR); // moving: fast scaling
                            StretchBlt(back, sx, sy, sW, sH, shotDc, 0, 0, W, H, SRCCOPY);
                        }
                        else
                        {
                            if (scaledDc == 0 || scaledW != sW || scaledH != sH)
                            {
                                (scaledDc, _) = Dib(screen, sW, sH, null, gdi);
                                SetStretchBltMode(scaledDc, HALFTONE);
                                SetBrushOrgEx(scaledDc, 0, 0, 0);
                                StretchBlt(scaledDc, 0, 0, sW, sH, shotDc, 0, 0, W, H, SRCCOPY);
                                scaledW = sW; scaledH = sH;
                            }
                            BitBlt(back, sx, sy, sW, sH, scaledDc, 0, 0, SRCCOPY);
                        }
                        foreach (var (bx, by, br) in Munch.BiteMarks(f.Bites))
                        {
                            int d = Math.Max(2, (int)(br * 2 * f.Shot.W));
                            AlphaBlend(back, (int)(f.Shot.X + bx * f.Shot.W) - d / 2, (int)(f.Shot.Y + by * f.Shot.H) - d / 2, d, d, biteDc, 0, 0, biteSrc, biteSrc, blend);
                        }
                    }
                    // Jaws: solid body down to each lip, then the teeth strips (interlocking when shut).
                    int mx = (int)f.Mouth.X;
                    FillRect(back, R(mx, f.Mouth.Y - 1, jawW, f.UpperLipY - f.Mouth.Y + 1), body);
                    FillRect(back, R(mx, f.LowerLipY, jawW, f.Mouth.Bottom - f.LowerLipY + 1), body);
                    AlphaBlend(back, mx, (int)f.UpperLipY, jawW, jawH, upDc, 0, 0, jawW, jawH, blend);
                    AlphaBlend(back, mx, (int)f.LowerLipY - jawH, jawW, jawH, loDc, 0, 0, jawW, jawH, blend);
                    int es = (int)(eye * f.EyeScale);
                    if (es > 2)
                        foreach (var ex in new[] { 0.30f, 0.70f })
                            AlphaBlend(back, (int)(W * ex) - es / 2, (int)(f.Mouth.Y * 0.5f) - es / 2, es, es, f.HappyEyes ? happyDc : eyeDc, 0, 0, eye, eye, blend);

                    BitBlt(wdc, 0, 0, W, H, back, 0, 0, SRCCOPY);
                    SetLayeredWindowAttributes(hwnd, 0, (byte)(Math.Clamp(f.Alpha, 0, 1) * 255), LWA_ALPHA);
                    while (PeekMessage(out var msg, 0, 0, 0, PM_REMOVE)) { TranslateMessage(msg); DispatchMessage(msg); }
                    DwmFlush(); // pace to the display's refresh
                }
            }
            finally { ReleaseDC(hwnd, wdc); }
            Program.Trace($"Muncher played in {clock.ElapsedMilliseconds} ms");
        }
        catch (Exception ex) { Program.Trace("Muncher failed: " + ex.Message); }
        finally
        {
            DestroyWindow(hwnd);
            for (int i = gdi.Count - 1; i >= 0; i--) { var h = gdi[i]; if (IsDc(h)) DeleteDC(h); else DeleteObject(h); } // DCs before their bitmaps
            ReleaseDC(0, screen);
        }
    }

    private static readonly HashSet<nint> Dcs = new();
    private static bool IsDc(nint h) => Dcs.Remove(h);

    /// <summary>A memory DC with a 32-bit top-down DIB (optionally filled with premultiplied BGRA).</summary>
    private static (nint Dc, nint Bits) Dib(nint screen, int w, int h, byte[]? pixels, List<nint> owned)
    {
        var bi = new BITMAPINFOHEADER { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        nint bmp = CreateDIBSection(screen, bi, 0, out nint bits, 0, 0);
        if (pixels is not null) Marshal.Copy(pixels, 0, bits, Math.Min(pixels.Length, w * h * 4));
        nint dc = CreateCompatibleDC(screen);
        SelectObject(dc, bmp);
        owned.Add(bmp);          // deleted after the DC (list order: DCs are added after their bitmaps)
        owned.Add(dc);
        Dcs.Add(dc);
        return (dc, bits);
    }

    private static RECT R(float x, float y, float w, float h) =>
        new() { Left = (int)x, Top = (int)y, Right = (int)MathF.Ceiling(x + w), Bottom = (int)MathF.Ceiling(y + h) };

    private static uint Rgb(NativeWrite.Core.Ink.ArgbColor c) => (uint)(c.R | (c.G << 8) | (c.B << 16));

    private static void StartSound(MunchColor color)
    {
        try
        {
            if (_wav is null)
            {
                var bytes = Munch.SoundWav();
                _wav = GC.AllocateArray<byte>(bytes.Length, pinned: true);
                bytes.CopyTo(_wav, 0);
            }
            PlaySound((nint)Unsafe.AsPointer(ref _wav[0]), 0, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
        }
        catch (Exception ex) { Program.Trace("Munch sound failed: " + ex.Message); }
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint msg, nint w, nint l) =>
        msg == WM_MOUSEACTIVATE ? MA_NOACTIVATE : DefWindowProc(hwnd, msg, w, l);
}
