namespace ForgeLine.Graphics;

/// <summary>
/// How far the picture may follow the brightness of the scene. The default leaves the exposure alone.
/// </summary>
/// <param name="Reference">Average brightness that needs no change, in stops: zero is a luminance of one.</param>
/// <param name="Darker">Most stops that the picture gets darker.</param>
/// <param name="Brighter">Most stops that the picture gets brighter.</param>
public readonly record struct GraphicsExposureRange(float Reference, float Darker, float Brighter)
{
    /// <summary>A match is judged from above. A wider range would be seen as pumping when the camera zooms.</summary>
    public const float MaximumStops = .25f;

    public bool Adapts => Darker > 0 || Brighter > 0;

    public void Validate()
    {
        if (!float.IsFinite(Reference) || Reference is < -12 or > 4) throw new ArgumentOutOfRangeException(nameof(Reference));
        if (!float.IsFinite(Darker) || Darker < 0) throw new ArgumentOutOfRangeException(nameof(Darker));
        if (!float.IsFinite(Brighter) || Brighter < 0 || Darker + Brighter > MaximumStops) throw new ArgumentOutOfRangeException(nameof(Brighter));
    }
}
