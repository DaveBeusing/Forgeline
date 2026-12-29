namespace ForgeLine.Presentation;

/// <summary>
/// How many chunks of the ground are in the graphics memory at full detail. The coarser levels of the whole map are always there.
/// </summary>
/// <param name="Enabled">False keeps every chunk at full detail.</param>
/// <param name="MaximumResidentChunks">
/// About 27 KiB each. With the default, a map of 8,192 m needs less than one and a half times the memory of a map of 4,096 m.
/// </param>
public readonly record struct TerrainResidencySettings(bool Enabled, int MaximumResidentChunks = 96)
{
    public static TerrainResidencySettings Default => new(true);
    public static TerrainResidencySettings Eager => new(false);

    /// <summary>A map of up to 16 x 16 chunks stays completely loaded.</summary>
    public TerrainResidencySettings ForGameplay(int chunkCount) =>
        chunkCount <= 256 ? this with { Enabled = false } : this;

    public void Validate()
    {
        if (MaximumResidentChunks is < 1 or > 4096)
            throw new ArgumentOutOfRangeException(nameof(MaximumResidentChunks));
    }
}
