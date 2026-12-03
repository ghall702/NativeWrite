using NativeWrite.Core.Capture;

namespace NativeWrite.Tests;

public class MunchTests
{
    [Fact]
    public void Timeline_StartsAsTheScreen_ChompsThreeTimes_AndFadesAway()
    {
        const int w = 1920, h = 1280;
        var start = Munch.Evaluate(0, w, h);
        Assert.Equal(0, start.Alpha);                                   // invisible at first: seamless with the real screen
        Assert.Equal(new Munch.Rect(0, 0, w, h), start.Shot);           // the screenshot exactly covers the screen

        foreach (var at in Munch.ChompAt)
        {
            var shut = Munch.Evaluate(at, w, h);
            Assert.Equal(1, shut.Alpha);
            Assert.InRange(shut.LowerLipY - shut.UpperLipY, shut.ToothPx - 1, shut.ToothPx + 1); // teeth interlock
        }
        var open = Munch.Evaluate(150, w, h);
        Assert.True(open.UpperLipY <= open.Mouth.Y + 1 && open.LowerLipY >= open.Mouth.Bottom - 1);

        // Each bite leaves less screenshot, and after the last one it's gone.
        float a1 = Munch.Evaluate(250, w, h).Shot.W, a2 = Munch.Evaluate(450, w, h).Shot.W, a3 = Munch.Evaluate(700, w, h).Shot.W;
        Assert.True(a1 > a2 && a2 > a3 && a3 > 0);
        Assert.True(Munch.Evaluate(800, w, h).Shot.IsEmpty);
        Assert.True(Munch.Evaluate(900, w, h).HappyEyes);
        Assert.Equal(0, Munch.Evaluate(Munch.DurationMs - 1, w, h).Alpha, 2);
    }

    [Fact]
    public void Sound_IsAValidShortWav_SameEveryTime()
    {
        var wav = Munch.SoundWav();
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
        int rate = BitConverter.ToInt32(wav, 24), dataBytes = BitConverter.ToInt32(wav, 40);
        Assert.Equal(wav.Length - 44, dataBytes);
        Assert.InRange(dataBytes / 2.0 / rate, 0.9, 1.2);
        Assert.Equal(wav, Munch.SoundWav());
        // Loud where the jaws close, quiet in between.
        double Rms(double fromMs, double toMs)
        {
            int a = 44 + (int)(fromMs / 1000 * rate) * 2, b = 44 + (int)(toMs / 1000 * rate) * 2;
            double sum = 0; int n = 0;
            for (int i = a; i < b; i += 2) { double v = BitConverter.ToInt16(wav, i); sum += v * v; n++; }
            return Math.Sqrt(sum / n);
        }
        Assert.True(Rms(320, 380) > 4 * Rms(150, 250));
    }

    [Theory]
    [InlineData(MunchColor.Blue)] [InlineData(MunchColor.Green)] [InlineData(MunchColor.Pink)] [InlineData(MunchColor.Purple)] [InlineData(MunchColor.Orange)]
    public void EveryColour_HasDistinctReadablePalette_AndSprites(MunchColor c)
    {
        var (body, shade, mouth) = Munch.Palette(c);
        Assert.NotEqual(body, shade);
        Assert.True(mouth.R + mouth.G + mouth.B < body.R + body.G + body.B); // dark mouth inside the body
        var strip = Munch.JawStrip(800, 40, c, upper: true, out int sh);
        Assert.Equal(800 * sh * 4, strip.Length);
        Assert.Equal(255, strip[3]);                                  // lip row is opaque
        Assert.Equal(64 * 64 * 4, Munch.Eye(64, false, c).Length);
    }

    [Fact]
    public void MunchSettings_RoundTripThroughPreferences()
    {
        var p = new NativeWrite.Core.Settings.AppPreferences { MunchAnimation = true, MunchSound = false, MunchColor = MunchColor.Purple };
        var back = NativeWrite.Core.Settings.AppPreferences.Deserialize(p.Serialize());
        Assert.True(back.MunchAnimation);
        Assert.False(back.MunchSound);
        Assert.Equal(MunchColor.Purple, back.MunchColor);
        Assert.False(new NativeWrite.Core.Settings.AppPreferences().MunchAnimation); // opt-in
    }
}
