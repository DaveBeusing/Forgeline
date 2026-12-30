namespace ForgeLine.Presentation;

public enum GroundCoverDensity { Off, Low, Medium, High, Ultra }

public enum GroundCoverKind : byte { MeadowGrass, DryGrass, Wheat, Stubble, LowCrop, Reeds }

/// <summary>
/// How much grass and crop stands around the camera. Up to <see cref="ReferenceDistanceMeters"/> every blade is drawn.
/// Further away there are fewer and wider ones, and at <see cref="RangeMeters"/> the last has sunk into the ground.
/// </summary>
public readonly record struct GroundCoverSettings(GroundCoverDensity Density)
{
    /// <summary>No cover is higher, so that the upper half of a standing soldier stays visible.</summary>
    public const float MaximumHeightMeters = .9f;
    internal const float ReferenceDistanceMeters = 45;
    /// <summary>Share of the range where the cover starts to sink.</summary>
    internal const float FadeStart = .7f;
    private const float CropGroundShare = .2f;

    public bool Enabled => Density != GroundCoverDensity.Off;

    internal float BladesPerSquareMeter => Density switch
    {
        GroundCoverDensity.Off => 0, GroundCoverDensity.Low => 18, GroundCoverDensity.Medium => 36, GroundCoverDensity.High => 54, _ => 72
    };

    /// <summary>The cover ends at half the distance, to relieve the graphics card.</summary>
    public bool Shortened { get; init; }

    internal float RangeMeters => Density switch
    {
        GroundCoverDensity.Off => 0, GroundCoverDensity.Low => 220, GroundCoverDensity.Medium => 320, GroundCoverDensity.High => 400, _ => 520
    } * (Shortened ? .5f : 1);

    /// <summary>Limits the instance memory. The nearest patches stay when a picture needs more.</summary>
    internal int MaximumPatches => Density switch
    {
        GroundCoverDensity.Off => 0, GroundCoverDensity.Low => 10_000, GroundCoverDensity.Medium => 18_000, GroundCoverDensity.High => 28_000, _ => 44_000
    };

    internal float BladesPerPatch => BladesPerSquareMeter * GroundCoverPatch.SizeMeters * GroundCoverPatch.SizeMeters;

    /// <summary>Blades of a patch that are drawn at a distance. The shader uses the same formula for every blade.</summary>
    internal float VisibleBlades(float distanceMeters) => BladesPerPatch * MathF.Pow(MathF.Min(1, ReferenceDistanceMeters / MathF.Max(distanceMeters, 1)), 1.5f);

    /// <summary>
    /// Share of the height that a crop model keeps. It is the low ground of the field below the plants of the cover,
    /// and it rises to its full height where they sink into the ground.
    /// </summary>
    internal float CropHeight(float distanceMeters)
    {
        if (!Enabled) return 1;
        float t = Math.Clamp((distanceMeters / RangeMeters - FadeStart) / (1 - FadeStart), 0, 1);
        return CropGroundShare + (1 - CropGroundShare) * t * t * (3 - 2 * t);
    }

    public void Validate()
    {
        if (!Enum.IsDefined(Density)) throw new ArgumentOutOfRangeException(nameof(Density));
    }
}
