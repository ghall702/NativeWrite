using NativeWrite.Core.Ink;

namespace NativeWrite.Core.Capture;

/// <summary>Colour of the screenshot muncher (Settings › Screen capture).</summary>
public enum MunchColor { Blue = 0, Green = 1, Pink = 2, Purple = 3, Orange = 4 }

/// <summary>
/// NativeWrite's screenshot "muncher": after a capture, the screen becomes a friendly monster that
/// chomps the screenshot in three bites (with a synthesized crunch) and fades away, while the
/// screenshot is already on its way into NativeWrite. The capture is taken before the monster is
/// shown, so the monster never appears in the screenshot.
/// Everything here is platform-neutral (timeline, sprites, sound); the Win32 window lives in
/// NativeWrite.Capture/MunchOverlay.cs.
/// </summary>
public static class Munch
{
    public const double DurationMs = 1150;

    public static (ArgbColor Body, ArgbColor Shade, ArgbColor Mouth) Palette(MunchColor c) => c switch
    {
        MunchColor.Green => (ArgbColor.FromRgb(0x34C46A), ArgbColor.FromRgb(0x1F8F49), ArgbColor.FromRgb(0x14301F)),
        MunchColor.Pink => (ArgbColor.FromRgb(0xF46BB8), ArgbColor.FromRgb(0xC9428E), ArgbColor.FromRgb(0x3A1430)),
        MunchColor.Purple => (ArgbColor.FromRgb(0x9B5CF0), ArgbColor.FromRgb(0x6E35C4), ArgbColor.FromRgb(0x24123F)),
        MunchColor.Orange => (ArgbColor.FromRgb(0xFF8A2B), ArgbColor.FromRgb(0xD9620C), ArgbColor.FromRgb(0x3A1C08)),
        _ => (ArgbColor.FromRgb(0x2F62F0), ArgbColor.FromRgb(0x1D44B8), ArgbColor.FromRgb(0x111A3A)),
    };

    // ---- Timeline -----------------------------------------------------------------------------

    /// <summary>Where everything is at <c>ms</c> into the animation, for a <c>w</c>×<c>h</c> pixel screen.</summary>
    public readonly record struct Frame(
        float Alpha,          // whole overlay opacity (fade in/out)
        Rect Mouth,           // dark mouth opening
        Rect Shot,            // the screenshot, shrinking as it is eaten (empty once swallowed)
        float UpperLipY,      // y of the upper lip line (teeth hang below it)
        float LowerLipY,      // y of the lower lip line (teeth stand above it)
        int Bites,            // bite marks taken out of the screenshot so far
        float EyeScale,       // eyes pop in
        bool HappyEyes,       // ^ ^ after swallowing
        float ToothPx);       // tooth height

    public readonly record struct Rect(float X, float Y, float W, float H)
    {
        public bool IsEmpty => W <= 0.5f || H <= 0.5f;
        public float Bottom => Y + H;
        public float Right => X + W;
    }

    // Closing moments (ms) — the sound's crunches are placed on these.
    public static readonly double[] ChompAt = { 330, 560, 780 };
    public const double GulpAt = 880;

    public static Frame Evaluate(double ms, int w, int h)
    {
        float unit = Math.Min(w, h);
        var mouth = new Rect(w * 0.06f, h * 0.30f, w * 0.88f, h * 0.64f);
        float midY = mouth.Y + mouth.H / 2;
        float tooth = unit * 0.075f;

        // Jaw openness 1 = lips at the mouth edges, 0 = lips meet in the middle.
        double open = ms switch
        {
            < 180 => 1,
            < 330 => 1 - Ease((ms - 180) / 150),
            < 430 => 0.62 * Ease((ms - 330) / 100),
            < 560 => 0.62 * (1 - Ease((ms - 430) / 130)),
            < 650 => 0.38 * Ease((ms - 560) / 90),
            < 780 => 0.38 * (1 - Ease((ms - 650) / 130)),
            < 880 => 0.06 * Math.Sin((ms - 780) / 100 * Math.PI), // a little chew
            _ => 0,
        };
        // Closed, the lips stay one tooth apart so the upper and lower teeth interlock.
        float half = (float)(open * (mouth.H / 2 - tooth / 2));

        // The screenshot: shrinks into the mouth, then shrinks with every bite.
        double scale = ms switch
        {
            < 330 => 0.82,
            < 560 => 0.60,
            < 780 => 0.36,
            _ => 0,
        };
        // Starts filling the whole screen (seamless with what was there), lands centred in the mouth.
        double t0 = Ease(Math.Min(1, ms / 180));
        float fitW = mouth.W, fitH = mouth.W * h / Math.Max(1f, w);
        if (fitH > mouth.H) { fitH = mouth.H; fitW = mouth.H * w / Math.Max(1f, h); }
        // Intro: from full screen down to 82 % of the mouth; then 60 % and 36 % after each bite.
        float sw = (float)(ms < 180 ? Lerp(w, fitW * 0.82, t0) : fitW * scale);
        float sh = sw * h / Math.Max(1f, w);
        float cx = (float)Lerp(w / 2.0, mouth.X + mouth.W / 2, t0), cy = (float)Lerp(h / 2.0, midY, t0);
        var shot = scale <= 0 ? new Rect(cx, cy, 0, 0) : new Rect(cx - sw / 2, cy - sh / 2, sw, sh);

        int bites = ms < 330 ? 0 : ms < 560 ? 1 : ms < 780 ? 2 : 3;
        float eye = ms < 60 ? 0 : (float)Overshoot(Math.Min(1, (ms - 60) / 220));
        float alpha = ms < 90 ? (float)(ms / 90) : ms > 950 ? (float)Math.Max(0, 1 - (ms - 950) / 200) : 1;
        return new Frame(alpha, mouth, shot, midY - half - tooth / 2, midY + half + tooth / 2, bites, eye, ms >= GulpAt, tooth);
    }

    private static double Ease(double t) { t = Math.Clamp(t, 0, 1); return 1 - Math.Pow(1 - t, 3); }
    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
    private static double Overshoot(double t) { const double s = 1.9; t -= 1; return t * t * ((s + 1) * t + s) + 1; }

    // ---- Sprites (BGRA, premultiplied, top-down) ----------------------------------------------

    /// <summary>
    /// The teeth strip of one jaw: a lip band in the body colour with rounded white teeth.
    /// Upper: lip at the top, teeth pointing down. Lower: mirrored. Height = 1.35 × tooth.
    /// The rest of each jaw is a solid body-colour rectangle the overlay fills itself.
    /// </summary>
    public static byte[] JawStrip(int width, int toothPx, MunchColor color, bool upper, out int height)
    {
        var (body, shade, _) = Palette(color);
        int lip = Math.Max(2, toothPx / 4);
        height = toothPx + lip + 2;
        var px = new byte[width * height * 4];
        int count = Math.Max(5, (int)Math.Round(width / (toothPx * 1.9)));
        float pitch = width / (float)count;
        float tw = pitch * 0.78f, r = tw * 0.42f;
        float offset = upper ? 0 : pitch / 2; // lower teeth sit between the upper ones
        for (int y = 0; y < height; y++)
        {
            int yy = upper ? y : height - 1 - y;      // distance from the lip edge
            for (int x = 0; x < width; x++)
            {
                float a = 0, cr = 0, cg = 0, cb = 0;
                // Lip band (body colour with a darker edge line).
                if (yy < lip)
                {
                    var c = yy >= lip - Math.Max(1, lip / 3) ? shade : body;
                    a = 1; cr = c.R / 255f; cg = c.G / 255f; cb = c.B / 255f;
                }
                else
                {
                    // Nearest tooth: a rounded rectangle hanging from the lip.
                    float local = ((x - offset) % pitch + pitch) % pitch - pitch / 2;
                    float ty = yy - lip;
                    float dx = MathF.Abs(local) - (tw / 2 - r), dy = ty - (toothPx - r);
                    float d = dx > 0 && dy > 0 ? MathF.Sqrt(dx * dx + dy * dy) - r : MathF.Max(MathF.Abs(local) - tw / 2, ty - toothPx);
                    float cov = Math.Clamp(0.5f - d, 0, 1);
                    if (cov > 0)
                    {
                        float shadeT = Math.Clamp(ty / toothPx, 0, 1);
                        float v = 1f - 0.10f * shadeT;  // slight shading towards the tip
                        a = cov; cr = cg = cb = v * cov;
                    }
                }
                int o = (y * width + x) * 4;
                px[o] = (byte)(cb * 255); px[o + 1] = (byte)(cg * 255); px[o + 2] = (byte)(cr * 255); px[o + 3] = (byte)(a * 255);
            }
        }
        return px;
    }

    /// <summary>One eye, <c>size</c>×<c>size</c>: white ball with outline and a pupil looking down, or a happy ^ arc.</summary>
    public static byte[] Eye(int size, bool happy, MunchColor color)
    {
        var (_, shade, mouth) = Palette(color);
        var px = new byte[size * size * 4];
        float c = (size - 1) / 2f, R = size * 0.46f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float dx = x - c, dy = y - c, d = MathF.Sqrt(dx * dx + dy * dy);
                float a = 0, r = 0, g = 0, b = 0;
                void Over(float cov, ArgbColor col) { cov = Math.Clamp(cov, 0, 1); r = col.R / 255f * cov + r * (1 - cov); g = col.G / 255f * cov + g * (1 - cov); b = col.B / 255f * cov + b * (1 - cov); a = cov + a * (1 - cov); }
                if (happy)
                {
                    // ^ shaped closed eye: thick arc.
                    float ad = MathF.Abs(MathF.Sqrt(dx * dx + (dy - size * 0.18f) * (dy - size * 0.18f)) - R * 0.62f);
                    float cov = dy < size * 0.18f ? 0.5f - (ad - size * 0.07f) : 0;
                    Over(cov, mouth);
                }
                else
                {
                    Over(0.5f - (d - R), shade);                                   // outline
                    Over(0.5f - (d - R * 0.86f), ArgbColor.FromRgb(0xFFFFFF));     // white
                    float px2 = dx, py2 = dy - R * 0.28f;                           // pupil looks down at the screenshot
                    float pd = MathF.Sqrt(px2 * px2 + py2 * py2);
                    Over(0.5f - (pd - R * 0.42f), mouth);
                    float hx = dx + R * 0.12f, hy = dy - R * 0.12f;                // highlight
                    Over(0.5f - (MathF.Sqrt(hx * hx + hy * hy) - R * 0.13f), ArgbColor.FromRgb(0xFFFFFF));
                }
                int o = (y * size + x) * 4;
                px[o] = (byte)(b * 255); px[o + 1] = (byte)(g * 255); px[o + 2] = (byte)(r * 255); px[o + 3] = (byte)(a * 255);
            }
        return px;
    }

    /// <summary>A round bite mark (mouth colour), drawn over the screenshot's edges after each chomp.</summary>
    public static byte[] Bite(int size, MunchColor color)
    {
        var (_, _, mouth) = Palette(color);
        var px = new byte[size * size * 4];
        float c = (size - 1) / 2f, R = size / 2f - 0.5f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = MathF.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                float cov = Math.Clamp(0.5f - (d - R), 0, 1);
                int o = (y * size + x) * 4;
                px[o] = (byte)(mouth.B * cov); px[o + 1] = (byte)(mouth.G * cov); px[o + 2] = (byte)(mouth.R * cov); px[o + 3] = (byte)(255 * cov);
            }
        return px;
    }

    /// <summary>Bite mark centres (relative to the screenshot rect, 0..1) for the first <c>bites</c> chomps.</summary>
    public static IEnumerable<(float X, float Y, float R)> BiteMarks(int bites)
    {
        // Each chomp takes scallops out of the top and bottom edges (where the teeth closed).
        float[][] marks =
        {
            new[] { 0.30f, 0f, 0.10f, 0.70f, 1f, 0.11f, 0.52f, 0f, 0.08f },
            new[] { 0.10f, 1f, 0.12f, 0.88f, 0f, 0.12f, 0.45f, 1f, 0.10f },
        };
        for (int i = 0; i < Math.Min(bites, marks.Length); i++)
            for (int k = 0; k < marks[i].Length; k += 3) yield return (marks[i][k], marks[i][k + 1], marks[i][k + 2]);
    }

    // ---- Sound ----------------------------------------------------------------------------------

    /// <summary>
    /// A cartoon munch, synthesized here (no third-party audio): three crunchy chomps timed to the
    /// jaws closing, then a little gulp. 16-bit mono PCM WAV.
    /// </summary>
    public static byte[] SoundWav(int sampleRate = 22050)
    {
        int n = (int)(sampleRate * 1.05);
        var buf = new float[n];
        var rng = new Random(7); // deterministic: the same munch every time
        foreach (var at in ChompAt)
        {
            int start = (int)(at / 1000 * sampleRate) - sampleRate / 100; // just before the teeth meet
            // Thump of the jaw.
            for (int i = 0; i < sampleRate * 0.09; i++)
            {
                int j = start + i; if (j < 0 || j >= n) continue;
                double t = i / (double)sampleRate;
                double f = 150 - 700 * t;                         // falling pitch
                buf[j] += (float)(Math.Sin(2 * Math.PI * Math.Max(45, f) * t) * Math.Exp(-t * 38) * 0.55);
            }
            // Crunch: granular band-passed noise bursts.
            double lp = 0, hp = 0, prev = 0;
            for (int i = 0; i < sampleRate * 0.16; i++)
            {
                int j = start + i; if (j < 0 || j >= n) continue;
                double t = i / (double)sampleRate;
                double grain = rng.NextDouble() < 0.06 ? 1 : 0.18; // crackle
                double noise = (rng.NextDouble() * 2 - 1) * grain;
                lp += (noise - lp) * 0.45;                           // low-pass
                hp = lp - prev; prev = lp;                           // high-pass → band
                buf[j] += (float)(hp * 1.6 * Math.Exp(-t * 22));
            }
        }
        // Gulp: a quick rising "bloop".
        int g0 = (int)(GulpAt / 1000 * sampleRate);
        double phase = 0;
        for (int i = 0; i < sampleRate * 0.12 && g0 + i < n; i++)
        {
            double t = i / (double)sampleRate;
            double f = 260 + 900 * t / 0.12;
            phase += 2 * Math.PI * f / sampleRate;
            double env = Math.Sin(Math.PI * Math.Min(1, t / 0.12));
            buf[g0 + i] += (float)(Math.Sin(phase) * env * 0.35);
        }

        float peak = buf.Max(MathF.Abs);
        float k = peak > 0 ? 0.85f / peak : 1;
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write("RIFF"u8); bw.Write(36 + n * 2); bw.Write("WAVE"u8);
        bw.Write("fmt "u8); bw.Write(16); bw.Write((short)1); bw.Write((short)1); bw.Write(sampleRate); bw.Write(sampleRate * 2); bw.Write((short)2); bw.Write((short)16);
        bw.Write("data"u8); bw.Write(n * 2);
        foreach (var s in buf) bw.Write((short)Math.Clamp(s * k * 32767, -32768, 32767));
        bw.Flush();
        return ms.ToArray();
    }
}
