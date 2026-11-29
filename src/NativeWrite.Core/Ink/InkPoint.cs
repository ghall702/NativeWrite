using System.Numerics;
using System.Runtime.InteropServices;

namespace NativeWrite.Core.Ink;

/// <summary>
/// A single raw input sample in page-local millimetres. Raw samples are preserved exactly
/// (no smoothing is baked in) so strokes can be re-rendered at any resolution and with
/// improved algorithms in future versions.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct InkPoint(float X, float Y, float Pressure, sbyte TiltX, sbyte TiltY, uint TimeMs)
{
    /// <summary>Pressure value used when the hardware reports no pressure. Never simulated.</summary>
    public const float NominalPressure = 0.5f;

    public Vector2 Position => new(X, Y);
    public InkPoint WithPosition(Vector2 p) => this with { X = p.X, Y = p.Y };
}
