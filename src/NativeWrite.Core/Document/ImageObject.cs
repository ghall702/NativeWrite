using NativeWrite.Core.Geometry;

namespace NativeWrite.Core.Document;

/// <summary>
/// An inserted bitmap (e.g. a screenshot). The pixels live in the asset store, referenced by
/// content hash; the object only holds placement. Immutable.
/// </summary>
public sealed record ImageObject
{
    public Guid Id { get; init; } = Guid.NewGuid();
    /// <summary>Content hash of the asset (lowercase hex SHA-256).</summary>
    public required string AssetId { get; init; }
    /// <summary>Displayed rectangle in page millimetres (the cropped region maps onto this).</summary>
    public required RectF Bounds { get; init; }
    /// <summary>Crop rectangle in normalised source coordinates (0..1).</summary>
    public RectF Crop { get; init; } = new(0, 0, 1, 1);
    public bool Locked { get; init; }
    public int PixelWidth { get; init; }
    public int PixelHeight { get; init; }

    public float CroppedAspect => PixelHeight == 0 ? 1 :
        (PixelWidth * Crop.Width) / (PixelHeight * Crop.Height);
}
