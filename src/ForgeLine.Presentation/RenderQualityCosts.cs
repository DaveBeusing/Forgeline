namespace ForgeLine.Presentation;

/// <summary>What a quality level may cost at most. A change that exceeds this needs a new decision.</summary>
/// <param name="TimePercent">Graphics time of a large battle in 1920 × 1080, relative to Medium.</param>
/// <param name="MemoryMegabytes">Graphics memory in 1920 × 1080 that depends on the settings, without models and streamed textures.</param>
public readonly record struct RenderQualityCosts(int TimePercent, int MemoryMegabytes)
{
    public static RenderQualityCosts Of(RenderQuality quality) => quality switch
    {
        RenderQuality.Low => new(40, 100),
        RenderQuality.Medium => new(100, 240),
        RenderQuality.High => new(130, 280),
        RenderQuality.Ultra => new(190, 430),
        _ => throw new ArgumentOutOfRangeException(nameof(quality))
    };
}
