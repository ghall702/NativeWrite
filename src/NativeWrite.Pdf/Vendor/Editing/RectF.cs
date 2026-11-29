// Adapted from PDFStudio commit dddd4eb, Editing/TextEditing.cs (RectF only).
namespace NativeWrite.Pdf.Editing;

/// <summary>Rectangle in PDF user space (points, y up).</summary>
public readonly record struct RectF(float Left, float Bottom, float Right, float Top)
{
    public float Width => Right - Left;
    public float Height => Top - Bottom;
    public bool Contains(float x, float y, float tol = 0) => x >= Left - tol && x <= Right + tol && y >= Bottom - tol && y <= Top + tol;
    public RectF Union(RectF o) => new(Math.Min(Left, o.Left), Math.Min(Bottom, o.Bottom), Math.Max(Right, o.Right), Math.Max(Top, o.Top));
    public bool Intersects(RectF o) => Left < o.Right && o.Left < Right && Bottom < o.Top && o.Bottom < Top;
    public RectF Inflate(float d) => new(Left - d, Bottom - d, Right + d, Top + d);
    public static RectF Empty => new(0, 0, 0, 0);
}
