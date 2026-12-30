using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>How finished frames reach the display.</summary>
public sealed record FramePresentationSettings
{
    /// <summary>Selectable frame limits. 0 means none.</summary>
    public static IReadOnlyList<int> FrameLimits { get; } = [0, 30, 60, 75, 90, 120, 141, 162, 237];
    /// <summary>Selectable brightest lights in nits. 0 means what the display reports.</summary>
    public static IReadOnlyList<int> HdrPeaks { get; } = [0, 300, 400, 500, 600, 700, 800, 900, 1000, 1200, 1400, 1600, 1800, 2000, 2500, 3000, 4000];
    /// <summary>Selectable brightness of white in the interface, in nits.</summary>
    public static IReadOnlyList<int> HdrInterfaces { get; } = [80, 100, 120, 140, 160, 180, 203, 230, 260, 300, 350, 400];
    public static FramePresentationSettings Default { get; } = new();

    public bool VerticalSync { get; init; } = true;
    public int FrameLimit { get; init; }
    public bool LowDelay { get; init; }

    /// <summary>Uses the wide brightness range where the display offers one.</summary>
    public bool HdrOutput { get; init; }
    public int HdrPeak { get; init; }
    public int HdrInterface { get; init; } = (int)GraphicsHdrSettings.PaperWhite;

    public GraphicsHdrSettings Hdr => new(HdrOutput, HdrPeak, HdrInterface);
    public GraphicsPresentationSettings Graphics => new(VerticalSync, LowDelay) { Hdr = Hdr };

    public void Validate()
    {
        if (!FrameLimits.Contains(FrameLimit)) throw new InvalidDataException($"FrameLimit must be one of {string.Join(", ", FrameLimits)}.");
        if (!HdrPeaks.Contains(HdrPeak)) throw new InvalidDataException($"HdrPeak must be one of {string.Join(", ", HdrPeaks)}.");
        if (!HdrInterfaces.Contains(HdrInterface)) throw new InvalidDataException($"HdrInterface must be one of {string.Join(", ", HdrInterfaces)}.");
    }
}
