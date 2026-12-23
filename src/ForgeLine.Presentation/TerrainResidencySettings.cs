namespace ForgeLine.Presentation;

/// <summary>GPU chunk residency only; authoritative terrain remains fully available.</summary>
public readonly record struct TerrainResidencySettings(bool Enabled, int MaximumResidentChunks = 128)
{
    public static TerrainResidencySettings Default => new(true, 128);
    public static TerrainResidencySettings Eager => new(false, 128);

    /// <summary>
    /// Keeps a map of up to 16 x 16 chunks completely on the GPU, about 57 KiB per chunk.
    /// The overview shows every chunk, and streaming them in would interrupt the zoom.
    /// </summary>
    public TerrainResidencySettings ForGameplay(int chunkCount) =>
        chunkCount <= 256 ? this with { Enabled = false } : this;

    public void Validate()
    {
        if (MaximumResidentChunks is < 1 or > 4096)
            throw new ArgumentOutOfRangeException(nameof(MaximumResidentChunks));
    }
}
