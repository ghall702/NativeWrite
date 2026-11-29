using System.Numerics;
using NativeWrite.Core.Input;

namespace NativeWrite.Tests;

public class InputRouterTests
{
    private sealed class Sink : IInputSink
    {
        public readonly List<string> Log = new();
        public Vector2 Panned;
        public float Scale = 1;
        public void InkBegin(uint id, PointerKind k, InkIntent i, PointerSample s) => Log.Add($"begin:{k}:{i}");
        public void InkContinue(uint id, ReadOnlySpan<PointerSample> s) => Log.Add("ink");
        public void InkEnd(uint id, bool discard) => Log.Add(discard ? "discard" : "end");
        public void GestureStarted() => Log.Add("gstart");
        public void Pan(Vector2 d) { Panned += d; Log.Add("pan"); }
        public void Manipulate(Vector2 a, Vector2 b, float s) { Scale *= s; Panned += b - a; Log.Add("manip"); }
        public void GestureEnded(Vector2 v) => Log.Add("gend");
        public void Tap(Vector2 p, PointerKind k) => Log.Add("tap");
        public void ContextRequested(Vector2 p) => Log.Add("context");
        public void Hover(Vector2? p, bool e) { }
        public void ZoomAt(Vector2 f, float factor) { Scale *= factor; Log.Add("zoom"); }
    }

    private static ulong _t = 1_000_000;
    private static PointerInputEvent E(uint id, PointerKind k, PointerAction a, float x, float y, ulong dtMs = 8,
        bool eraser = false, bool barrel = false, float contact = 10, bool left = true, float pressure = 0.5f)
    {
        _t += dtMs * 1000;
        return new PointerInputEvent
        {
            PointerId = id, Kind = k, Action = a, IsEraser = eraser, IsBarrelButtonPressed = barrel, ContactSizeDip = contact,
            IsLeftButton = left,
            Samples = new[] { new PointerSample(new Vector2(x, y), k == PointerKind.Pen ? pressure : float.NaN, 0, 0, _t) },
        };
    }

    [Fact]
    public void PenWrites_FingerPans_WithoutModeSwitch()
    {
        var sink = new Sink(); var r = new InputRouter(sink, InputSettings.Tablet);
        r.Process(E(1, PointerKind.Pen, PointerAction.Down, 10, 10));
        r.Process(E(1, PointerKind.Pen, PointerAction.Move, 20, 10));
        r.Process(E(1, PointerKind.Pen, PointerAction.Up, 30, 10));
        r.Process(E(1, PointerKind.Pen, PointerAction.Leave, 30, 10));
        Assert.Contains("begin:Pen:ActiveTool", sink.Log);
        Assert.Contains("end", sink.Log);

        sink.Log.Clear();
        r.Process(E(5, PointerKind.Touch, PointerAction.Down, 100, 100, dtMs: 400));
        r.Process(E(5, PointerKind.Touch, PointerAction.Move, 100, 150));
        r.Process(E(5, PointerKind.Touch, PointerAction.Up, 100, 200));
        Assert.DoesNotContain(sink.Log, l => l.StartsWith("begin"));
        Assert.Equal(100f, sink.Panned.Y, 1);
    }

    [Fact]
    public void PalmResting_WhileWriting_IsIgnored()
    {
        var sink = new Sink(); var r = new InputRouter(sink, InputSettings.Tablet);
        r.Process(E(1, PointerKind.Pen, PointerAction.Down, 10, 10));
        r.Process(E(7, PointerKind.Touch, PointerAction.Down, 300, 300, contact: 15)); // palm lands
        r.Process(E(7, PointerKind.Touch, PointerAction.Move, 320, 330));
        r.Process(E(1, PointerKind.Pen, PointerAction.Move, 40, 10));
        r.Process(E(1, PointerKind.Pen, PointerAction.Up, 50, 10));
        r.Process(E(7, PointerKind.Touch, PointerAction.Move, 340, 360)); // palm still resting after pen lifts
        r.Process(E(7, PointerKind.Touch, PointerAction.Up, 340, 360));
        Assert.Equal(Vector2.Zero, sink.Panned);
        Assert.DoesNotContain("pan", sink.Log);
    }

    [Fact]
    public void HoveringPen_SuppressesNewTouches_ButExpires()
    {
        var sink = new Sink(); var r = new InputRouter(sink, InputSettings.Tablet);
        r.Process(E(1, PointerKind.Pen, PointerAction.Hover, 10, 10));
        r.Process(E(9, PointerKind.Touch, PointerAction.Down, 100, 100));
        r.Process(E(9, PointerKind.Touch, PointerAction.Move, 100, 200));
        r.Process(E(9, PointerKind.Touch, PointerAction.Up, 100, 200));
        Assert.Equal(Vector2.Zero, sink.Panned);
        // Missed "leave" event: after 1 s without pen events, touch works again.
        r.Process(E(10, PointerKind.Touch, PointerAction.Down, 100, 100, dtMs: 1500));
        r.Process(E(10, PointerKind.Touch, PointerAction.Move, 100, 200));
        Assert.NotEqual(Vector2.Zero, sink.Panned);
    }

    [Fact]
    public void LargeContact_IsRejectedAsPalm()
    {
        var sink = new Sink(); var r = new InputRouter(sink, InputSettings.Tablet);
        r.Process(E(3, PointerKind.Touch, PointerAction.Down, 100, 100, contact: 120));
        r.Process(E(3, PointerKind.Touch, PointerAction.Move, 100, 200));
        Assert.Equal(Vector2.Zero, sink.Panned);
    }

    [Fact]
    public void PenDown_CancelsActiveGesture()
    {
        var sink = new Sink(); var r = new InputRouter(sink, InputSettings.Tablet);
        r.Process(E(3, PointerKind.Touch, PointerAction.Down, 100, 100));
        r.Process(E(3, PointerKind.Touch, PointerAction.Move, 100, 150));
        var before = sink.Panned;
        r.Process(E(1, PointerKind.Pen, PointerAction.Down, 10, 10));
        r.Process(E(3, PointerKind.Touch, PointerAction.Move, 100, 300)); // finger keeps moving
        Assert.Equal(before, sink.Panned);
        Assert.Contains("gend", sink.Log);
        Assert.Contains("begin:Pen:ActiveTool", sink.Log);
    }

    [Fact]
    public void TwoFingerPinch_Zooms()
    {
        var sink = new Sink(); var r = new InputRouter(sink, InputSettings.Tablet);
        r.Process(E(3, PointerKind.Touch, PointerAction.Down, 100, 100));
        r.Process(E(4, PointerKind.Touch, PointerAction.Down, 200, 100));
        r.Process(E(4, PointerKind.Touch, PointerAction.Move, 300, 100));
        Assert.Equal(2f, sink.Scale, 2);
    }

    [Fact]
    public void Tap_IsReported()
    {
        var sink = new Sink(); var r = new InputRouter(sink, InputSettings.Tablet);
        r.Process(E(3, PointerKind.Touch, PointerAction.Down, 100, 100));
        r.Process(E(3, PointerKind.Touch, PointerAction.Up, 101, 101, dtMs: 60));
        Assert.Contains("tap", sink.Log);
    }

    [Fact]
    public void EraserEnd_AndBarrelButton_MapToIntents()
    {
        var sink = new Sink();
        var r = new InputRouter(sink, InputSettings.Tablet with { BarrelButton = BarrelButtonAction.Lasso });
        r.Process(E(1, PointerKind.Pen, PointerAction.Down, 10, 10, eraser: true));
        r.Process(E(1, PointerKind.Pen, PointerAction.Up, 10, 10));
        r.Process(E(2, PointerKind.Pen, PointerAction.Down, 10, 10, barrel: true));
        Assert.Contains("begin:Pen:Eraser", sink.Log);
        Assert.Contains("begin:Pen:Lasso", sink.Log);
    }

    [Fact]
    public void FingerDrawing_SecondFingerQuickly_TurnsStrokeIntoGesture()
    {
        var sink = new Sink(); var r = new InputRouter(sink, InputSettings.Smartboard);
        r.Process(E(3, PointerKind.Touch, PointerAction.Down, 100, 100));
        r.Process(E(4, PointerKind.Touch, PointerAction.Down, 200, 100, dtMs: 50));
        Assert.Contains("begin:Touch:ActiveTool", sink.Log);
        Assert.Contains("discard", sink.Log);
        r.Process(E(4, PointerKind.Touch, PointerAction.Move, 260, 100));
        Assert.Contains("manip", sink.Log);
    }

    [Fact]
    public void FingerDrawing_SlowSecondContact_IsIgnoredWhileDrawing()
    {
        var sink = new Sink(); var r = new InputRouter(sink, InputSettings.Smartboard);
        r.Process(E(3, PointerKind.Touch, PointerAction.Down, 100, 100));
        r.Process(E(3, PointerKind.Touch, PointerAction.Move, 200, 100));
        r.Process(E(4, PointerKind.Touch, PointerAction.Down, 400, 400, dtMs: 400));
        r.Process(E(4, PointerKind.Touch, PointerAction.Move, 450, 450));
        Assert.DoesNotContain("discard", sink.Log);
        Assert.Equal(Vector2.Zero, sink.Panned);
    }

    [Fact]
    public void CaptureLost_StillCommitsInk()
    {
        var sink = new Sink(); var r = new InputRouter(sink, InputSettings.Tablet);
        r.Process(E(1, PointerKind.Pen, PointerAction.Down, 10, 10));
        r.Process(E(1, PointerKind.Pen, PointerAction.Cancel, 20, 10));
        Assert.Equal("end", sink.Log[^1]);
    }

    [Fact]
    public void Mouse_DrawsOnDesktop_PansOnTablet_CtrlWheelZooms()
    {
        var s1 = new Sink(); new InputRouter(s1, InputSettings.Desktop).Process(E(1, PointerKind.Mouse, PointerAction.Down, 0, 0));
        Assert.Contains("begin:Mouse:ActiveTool", s1.Log);
        var s2 = new Sink(); var r2 = new InputRouter(s2, InputSettings.Tablet);
        r2.Process(E(1, PointerKind.Mouse, PointerAction.Down, 0, 0));
        r2.Process(E(1, PointerKind.Mouse, PointerAction.Move, 0, 50));
        Assert.Equal(50f, s2.Panned.Y, 1);
        r2.ProcessWheel(Vector2.Zero, 120, false, ctrl: true, shift: false);
        Assert.True(s2.Scale > 1);
    }

    [Fact]
    public void Kinetic_Decays()
    {
        var k = new KineticScroller();
        k.Start(new Vector2(0, 3000));
        float total = 0;
        for (int i = 0; i < 300 && k.IsActive; i++) total += k.Step(1 / 120f).Y;
        Assert.False(k.IsActive);
        Assert.InRange(total, 400, 900);
    }
}
