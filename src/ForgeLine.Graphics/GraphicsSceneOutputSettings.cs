namespace ForgeLine.Graphics;

/// <param name="ResolutionScale">Size of the world relative to the window. Temporal antialiasing makes a picture of full size from it.</param>
/// <param name="VariableScale">With temporal antialiasing the size may change between frames, up to <paramref name="ResolutionScale"/>. See <see cref="IGraphicsDevice.SetWorldScale"/>.</param>
public readonly record struct GraphicsSceneOutputSettings(bool Enabled, float Exposure, bool AcesFitted, float ResolutionScale = 1, bool VariableScale = false)
{
    public const float SmallestScale = .5f;

    public void Validate()
    {
        if (!float.IsFinite(Exposure) || Exposure <= 0 || Exposure > 16)
            throw new ArgumentOutOfRangeException(nameof(Exposure));
        if (!float.IsFinite(ResolutionScale) || ResolutionScale is < SmallestScale or > 1 || (!Enabled && (ResolutionScale != 1 || VariableScale)))
            throw new ArgumentOutOfRangeException(nameof(ResolutionScale));
    }
}
