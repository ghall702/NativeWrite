using System.Numerics;

namespace NativeWrite.Core.Input;

/// <summary>
/// Routes pen, touch and mouse input without explicit mode switching:
///   pen → ink (eraser end → erase, barrel → configurable),
///   one finger → pan (or ink in finger-drawing mode), two fingers → pinch-zoom + pan,
///   palm / touches near an active or hovering pen → ignored for the contact's lifetime,
///   pen down during a gesture → the gesture is cancelled so writing is never disturbed.
/// Deterministic: all timing uses event timestamps, which makes it unit-testable.
/// </summary>
public sealed class InputRouter
{
    private enum Role { Rejected, Ink, Gesture }

    private sealed class Contact
    {
        public uint Id;
        public PointerKind Kind;
        public Role Role;
        public Vector2 Start, Last;
        public ulong StartUs;
        public bool ExceededSlop;
    }

    private readonly IInputSink _sink;
    private readonly Dictionary<uint, Contact> _contacts = new();
    private readonly List<Contact> _gesture = new();
    private readonly VelocityTracker _velocity = new();
    private Vector2 _prevCentroid;
    private float _prevSpan;
    private bool _gestureActive;
    private bool _penInRange;
    private uint? _penInkId;
    private ulong _lastPenUpUs;
    private ulong _lastPenSeenUs;
    private const ulong PenRangeTimeoutUs = 1_000_000;
    private bool _gestureTapCandidate;

    public InputRouter(IInputSink sink, InputSettings settings)
    {
        _sink = sink;
        Settings = settings;
    }

    public InputSettings Settings { get; set; }
    public bool IsInking => _contacts.Values.Any(c => c.Role == Role.Ink);
    public bool IsGesturing => _gestureActive;
    public bool PenInRange => _penInRange;

    public void Process(PointerInputEvent e)
    {
        switch (e.Kind)
        {
            case PointerKind.Pen: ProcessPen(e); break;
            case PointerKind.Touch: ProcessTouch(e); break;
            case PointerKind.Mouse: ProcessMouse(e); break;
        }
    }

    /// <summary>Mouse wheel / precision touchpad. Ctrl+wheel (and touchpad pinch) zooms.</summary>
    public void ProcessWheel(Vector2 position, int delta, bool horizontal, bool ctrl, bool shift)
    {
        if (ctrl)
        {
            _sink.ZoomAt(position, MathF.Pow(1.0018f, delta));
            return;
        }
        float amount = delta / 120f * 64f;
        _sink.Pan(horizontal || shift ? new Vector2(-amount, 0) : new Vector2(0, amount));
    }

    // ---- Pen ---------------------------------------------------------------------------------

    private void ProcessPen(PointerInputEvent e)
    {
        _lastPenSeenUs = e.TimestampUs;
        switch (e.Action)
        {
            case PointerAction.Hover:
                _penInRange = true;
                _sink.Hover(e.Position, e.IsEraser);
                break;
            case PointerAction.Leave:
                _penInRange = false;
                _sink.Hover(null, false);
                break;
            case PointerAction.Down:
            {
                _penInRange = true;
                // Pen always wins: cancel any touch gesture and silence its fingers (palm).
                if (_gestureActive) CancelGesture();
                foreach (var c in _contacts.Values.Where(c => c.Kind == PointerKind.Touch && c.Role == Role.Ink).ToList())
                {
                    _sink.InkEnd(c.Id, discard: false);
                    c.Role = Role.Rejected;
                }
                var intent = e.IsEraser ? InkIntent.Eraser
                    : e.IsBarrelButtonPressed ? Settings.BarrelButton switch
                    {
                        BarrelButtonAction.Eraser => InkIntent.Eraser,
                        BarrelButtonAction.Lasso => InkIntent.Lasso,
                        _ => InkIntent.ActiveTool,
                    }
                    : InkIntent.ActiveTool;
                var contact = Add(e, Role.Ink);
                _penInkId = contact.Id;
                _sink.Hover(null, false);
                _sink.InkBegin(e.PointerId, PointerKind.Pen, intent, e.Samples[0]);
                if (e.Samples.Length > 1) _sink.InkContinue(e.PointerId, e.Samples.AsSpan(1));
                break;
            }
            case PointerAction.Move:
                if (_contacts.TryGetValue(e.PointerId, out var pc) && pc.Role == Role.Ink)
                    _sink.InkContinue(e.PointerId, e.Samples);
                else
                {
                    _penInRange = true;
                    _sink.Hover(e.Position, e.IsEraser);
                }
                break;
            case PointerAction.Up:
            case PointerAction.Cancel:
                if (_contacts.Remove(e.PointerId, out var up) && up.Role == Role.Ink)
                {
                    if (e.Action == PointerAction.Up && e.Samples.Length > 0) _sink.InkContinue(e.PointerId, e.Samples);
                    // Cancel (capture lost) still commits: never lose ink the user saw.
                    _sink.InkEnd(e.PointerId, discard: false);
                }
                _penInkId = null;
                _lastPenUpUs = e.TimestampUs;
                break;
        }
    }

    // ---- Touch -------------------------------------------------------------------------------

    private bool LooksLikePalm(PointerInputEvent e)
    {
        if (!Settings.PalmRejection) return false;
        if (!e.TouchConfident) return true;
        if (_penInkId.HasValue) return true;
        if (_penInRange && e.TimestampUs - _lastPenSeenUs < PenRangeTimeoutUs) return true;
        if (_lastPenUpUs != 0 && e.TimestampUs - _lastPenUpUs < (ulong)Settings.PenCooldownMs * 1000) return true;
        if (e.ContactSizeDip > Settings.PalmContactSizeDip) return true;
        return false;
    }

    private void ProcessTouch(PointerInputEvent e)
    {
        switch (e.Action)
        {
            case PointerAction.Down:
            {
                if (LooksLikePalm(e)) { Add(e, Role.Rejected); return; }
                if (Settings.TouchDraws)
                {
                    var inking = _contacts.Values.FirstOrDefault(c => c.Kind == PointerKind.Touch && c.Role == Role.Ink);
                    if (inking is not null)
                    {
                        bool withinGrace = e.TimestampUs - inking.StartUs < (ulong)Settings.TwoFingerGraceMs * 1000
                                           && Vector2.Distance(inking.Start, inking.Last) < Settings.TouchSlopDip * 2;
                        if (withinGrace)
                        {
                            // It was the start of a two-finger gesture, not a stroke.
                            _sink.InkEnd(inking.Id, discard: true);
                            inking.Role = Role.Gesture;
                            var second = Add(e, Role.Gesture);
                            BeginGesture(inking, second);
                        }
                        else Add(e, Role.Rejected); // resting finger/palm while drawing
                        return;
                    }
                    if (_gestureActive) { JoinGesture(Add(e, Role.Gesture)); return; }
                    Add(e, Role.Ink);
                    _sink.InkBegin(e.PointerId, PointerKind.Touch, InkIntent.ActiveTool, e.Samples[0]);
                    return;
                }
                var g = Add(e, Role.Gesture);
                if (_gestureActive) JoinGesture(g); else BeginGesture(g);
                break;
            }
            case PointerAction.Move:
            {
                if (!_contacts.TryGetValue(e.PointerId, out var c)) return;
                var prev = c.Last;
                c.Last = e.Position;
                if (!c.ExceededSlop && Vector2.Distance(c.Start, c.Last) > Settings.TouchSlopDip) c.ExceededSlop = true;
                if (c.Role == Role.Ink) _sink.InkContinue(e.PointerId, e.Samples);
                else if (c.Role == Role.Gesture) UpdateGesture(e.TimestampUs);
                break;
            }
            case PointerAction.Up:
            case PointerAction.Cancel:
                EndContact(e);
                break;
        }
    }

    // ---- Mouse -------------------------------------------------------------------------------

    private void ProcessMouse(PointerInputEvent e)
    {
        switch (e.Action)
        {
            case PointerAction.Down:
                if (e.IsRightButton) { _sink.ContextRequested(e.Position); return; }
                if (e.IsLeftButton && Settings.MouseDraws)
                {
                    Add(e, Role.Ink);
                    _sink.InkBegin(e.PointerId, PointerKind.Mouse, InkIntent.ActiveTool, e.Samples[0]);
                }
                else if (e.IsLeftButton || e.IsMiddleButton) BeginGesture(Add(e, Role.Gesture));
                break;
            case PointerAction.Move:
                if (_contacts.TryGetValue(e.PointerId, out var c))
                {
                    c.Last = e.Position;
                    if (!c.ExceededSlop && Vector2.Distance(c.Start, c.Last) > 3) c.ExceededSlop = true;
                    if (c.Role == Role.Ink) _sink.InkContinue(e.PointerId, e.Samples);
                    else if (c.Role == Role.Gesture) UpdateGesture(e.TimestampUs);
                }
                else _sink.Hover(e.Position, false);
                break;
            case PointerAction.Up:
            case PointerAction.Cancel:
                EndContact(e);
                break;
            case PointerAction.Leave:
                _sink.Hover(null, false);
                break;
        }
    }

    // ---- Shared ------------------------------------------------------------------------------

    private Contact Add(PointerInputEvent e, Role role)
    {
        var c = new Contact { Id = e.PointerId, Kind = e.Kind, Role = role, Start = e.Position, Last = e.Position, StartUs = e.TimestampUs };
        _contacts[e.PointerId] = c;
        return c;
    }

    private void EndContact(PointerInputEvent e)
    {
        if (!_contacts.Remove(e.PointerId, out var c)) return;
        c.Last = e.Position;
        switch (c.Role)
        {
            case Role.Ink:
                _sink.InkEnd(c.Id, discard: false);
                break;
            case Role.Gesture:
            {
                // Apply the final movement reported with the lift.
                if (!c.ExceededSlop && Vector2.Distance(c.Start, c.Last) > Settings.TouchSlopDip) c.ExceededSlop = true;
                if (_gesture.Count == 1 && c.ExceededSlop) UpdateGesture(e.TimestampUs);
                bool wasTap = _gestureTapCandidate && _gesture.Count == 1 && !c.ExceededSlop
                              && e.TimestampUs - c.StartUs < 350_000;
                _gesture.Remove(c);
                if (_gesture.Count == 0)
                {
                    _gestureActive = false;
                    if (wasTap) { _sink.GestureEnded(Vector2.Zero); _sink.Tap(c.Start, c.Kind); }
                    else _sink.GestureEnded(Settings.Inertia && c.Kind == PointerKind.Touch ? _velocity.Velocity(e.TimestampUs) : Vector2.Zero);
                }
                else ResetGestureReference(e.TimestampUs);
                break;
            }
        }
    }

    private void BeginGesture(params Contact[] contacts)
    {
        _gesture.Clear();
        _gesture.AddRange(contacts);
        _gestureActive = true;
        _gestureTapCandidate = contacts.Length == 1;
        _velocity.Reset();
        _sink.GestureStarted();
        ResetGestureReference(contacts[0].StartUs);
    }

    private void JoinGesture(Contact c)
    {
        if (_gesture.Count >= 2) { c.Role = Role.Rejected; return; } // only two fingers drive the transform
        _gesture.Add(c);
        _gestureTapCandidate = false;
        ResetGestureReference(c.StartUs);
    }

    private void ResetGestureReference(ulong ts)
    {
        _prevCentroid = Centroid();
        _prevSpan = Span();
        _velocity.Reset();
        _velocity.Add(ts, _prevCentroid);
    }

    private void UpdateGesture(ulong ts)
    {
        if (!_gestureActive || _gesture.Count == 0) return;
        if (_gesture.Count == 1)
        {
            var c = _gesture[0];
            if (!c.ExceededSlop) return; // still a potential tap
            var centroid = c.Last;
            _sink.Pan(centroid - _prevCentroid);
            _prevCentroid = centroid;
            _velocity.Add(ts, centroid);
            return;
        }
        var cen = Centroid();
        float span = Span();
        float scale = _prevSpan > 1 && span > 1 ? span / _prevSpan : 1f;
        _sink.Manipulate(_prevCentroid, cen, scale);
        _prevCentroid = cen;
        _prevSpan = span;
        _velocity.Add(ts, cen);
    }

    private void CancelGesture()
    {
        foreach (var c in _gesture) c.Role = Role.Rejected;
        _gesture.Clear();
        _gestureActive = false;
        _sink.GestureEnded(Vector2.Zero);
    }

    private Vector2 Centroid()
    {
        if (_gesture.Count == 0) return Vector2.Zero;
        if (_gesture.Count == 1) return _gesture[0].Last;
        return (_gesture[0].Last + _gesture[1].Last) / 2;
    }

    private float Span() => _gesture.Count >= 2 ? Vector2.Distance(_gesture[0].Last, _gesture[1].Last) : 0;
}

/// <summary>Estimates gesture velocity from the last ~100 ms of samples.</summary>
internal sealed class VelocityTracker
{
    private readonly (ulong T, Vector2 P)[] _ring = new (ulong, Vector2)[16];
    private int _count, _head;

    public void Reset() { _count = 0; _head = 0; }

    public void Add(ulong t, Vector2 p)
    {
        _ring[_head] = (t, p);
        _head = (_head + 1) % _ring.Length;
        if (_count < _ring.Length) _count++;
    }

    public Vector2 Velocity(ulong now)
    {
        if (_count < 2) return Vector2.Zero;
        var newest = _ring[(_head - 1 + _ring.Length) % _ring.Length];
        if (now - newest.T > 80_000) return Vector2.Zero; // finger rested before lifting
        (ulong T, Vector2 P) oldest = newest;
        for (int i = 2; i <= _count; i++)
        {
            var s = _ring[(_head - i + _ring.Length) % _ring.Length];
            if (newest.T - s.T > 100_000) break;
            oldest = s;
        }
        double dt = (newest.T - oldest.T) / 1e6;
        return dt <= 0.005 ? Vector2.Zero : (newest.P - oldest.P) / (float)dt;
    }
}

/// <summary>Kinetic scrolling with exponential friction. Disabled when reduced motion is requested.</summary>
public sealed class KineticScroller
{
    private Vector2 _velocity;
    public bool IsActive => _velocity.LengthSquared() > 0;
    public float Friction { get; set; } = 4.5f;   // 1/s
    public float MaxSpeed { get; set; } = 9000f;  // DIP/s

    public void Start(Vector2 velocity)
    {
        if (velocity.Length() > MaxSpeed) velocity = Vector2.Normalize(velocity) * MaxSpeed;
        _velocity = velocity.Length() < 120 ? Vector2.Zero : velocity;
    }

    public void Stop() => _velocity = Vector2.Zero;

    /// <summary>Advances the animation; returns the displacement for this frame.</summary>
    public Vector2 Step(float dtSeconds)
    {
        if (!IsActive) return Vector2.Zero;
        dtSeconds = Math.Clamp(dtSeconds, 0f, 0.05f);
        var d = _velocity * dtSeconds;
        _velocity *= MathF.Exp(-Friction * dtSeconds);
        if (_velocity.Length() < 25) _velocity = Vector2.Zero;
        return d;
    }
}
