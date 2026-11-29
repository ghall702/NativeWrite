using System.Numerics;

namespace NativeWrite.Core.Input;

public enum PointerKind : byte { Pen, Touch, Mouse }

public enum PointerAction : byte { Down, Move, Up, Cancel, Hover, Leave }

/// <summary>One digitiser sample in screen DIPs. Pressure is NaN when the device reports none.</summary>
public readonly record struct PointerSample(Vector2 Position, float Pressure, float TiltX, float TiltY, ulong TimestampUs)
{
    public bool HasPressure => !float.IsNaN(Pressure);
}

/// <summary>
/// Normalised pointer event produced by the platform layer (WinUI pointer events plus the
/// coalesced intermediate points). Samples are ordered oldest-to-newest and include the
/// current position as the last element.
/// </summary>
public sealed class PointerInputEvent
{
    public uint PointerId { get; init; }
    public PointerKind Kind { get; init; }
    public PointerAction Action { get; init; }
    public required PointerSample[] Samples { get; init; }
    public bool IsEraser { get; init; }
    public bool IsBarrelButtonPressed { get; init; }
    public bool IsLeftButton { get; init; }
    public bool IsRightButton { get; init; }
    public bool IsMiddleButton { get; init; }
    /// <summary>Touch contact size in DIPs (0 if unknown); large contacts are palms.</summary>
    public float ContactSizeDip { get; init; }
    /// <summary>False when the platform flags the contact as unintentional (low touch confidence).</summary>
    public bool TouchConfident { get; init; } = true;

    public PointerSample Current => Samples[^1];
    public Vector2 Position => Samples[^1].Position;
    public ulong TimestampUs => Samples[^1].TimestampUs;
}

/// <summary>What a stroke started by the router should do.</summary>
public enum InkIntent : byte
{
    /// <summary>Use the currently selected tool.</summary>
    ActiveTool,
    /// <summary>Hardware eraser end or eraser barrel button.</summary>
    Eraser,
    /// <summary>Barrel button mapped to selection.</summary>
    Lasso,
}

public enum BarrelButtonAction : byte { None, Eraser, Lasso }

/// <summary>Receives routed input. Implemented by the editor.</summary>
public interface IInputSink
{
    void InkBegin(uint pointerId, PointerKind kind, InkIntent intent, PointerSample sample);
    void InkContinue(uint pointerId, ReadOnlySpan<PointerSample> samples);
    /// <summary>Ends a stroke. <paramref name="discard"/> is true only when a finger stroke turned out to be a gesture.</summary>
    void InkEnd(uint pointerId, bool discard);
    void GestureStarted();
    void Pan(Vector2 deltaDip);
    void Manipulate(Vector2 previousCentroid, Vector2 centroid, float scale);
    void GestureEnded(Vector2 velocityDipPerSecond);
    void Tap(Vector2 position, PointerKind kind);
    void ContextRequested(Vector2 position);
    void Hover(Vector2? position, bool eraser);
    void ZoomAt(Vector2 focal, float factor);
}
