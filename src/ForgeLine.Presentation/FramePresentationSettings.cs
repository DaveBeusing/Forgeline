using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>How finished frames reach the display.</summary>
public sealed record FramePresentationSettings
{
    /// <summary>Selectable frame limits. 0 means none.</summary>
    public static IReadOnlyList<int> FrameLimits { get; } = [0, 30, 60, 75, 90, 120, 141, 162, 237];
    public static FramePresentationSettings Default { get; } = new();

    public bool VerticalSync { get; init; } = true;
    public int FrameLimit { get; init; }
    public bool LowDelay { get; init; }

    public GraphicsPresentationSettings Graphics => new(VerticalSync, LowDelay);

    public void Validate()
    {
        if (!FrameLimits.Contains(FrameLimit)) throw new InvalidDataException($"FrameLimit must be one of {string.Join(", ", FrameLimits)}.");
    }
}
