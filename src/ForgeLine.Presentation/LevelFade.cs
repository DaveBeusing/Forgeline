namespace ForgeLine.Presentation;

/// <summary>
/// The change of an object from one detail level to another. For a short time both levels are drawn, and a fixed pattern
/// gives each pixel to one of them. The opacity of an instance carries the shares, see LevelFade.hlsli.
/// </summary>
internal readonly record struct LevelFade(int Level, int From, uint Start)
{
    internal const uint Milliseconds = 250;
    // The graphics card has 22 bits for the moment.
    private const uint Mask = 0x3F_FFFF;

    /// <summary>The moment as the graphics card knows it. Zero means that levels change at once.</summary>
    internal static uint Clock(double milliseconds) => ((uint)(ulong)milliseconds & Mask) + 1;

    /// <summary>Opacity of the level that has this share of the pixels.</summary>
    internal static float Coming(float share) => 2 + share;

    /// <summary>Opacity of the other level.</summary>
    internal static float Going(float share) => -share;

    /// <summary>Opacity of something that covers only a share of the pixels that its object has.</summary>
    internal static float Covering(float opacity, float share) => share >= 1 ? opacity : opacity > 1 ? Coming((opacity - 2) * share)
        : opacity < 0 ? Going(1 - (1 + opacity) * share) : Coming(share);

    internal LevelFade Next(int level, uint clock) => level != Level ? new(level, Level, clock) : From != level && ShareAt(clock) >= 1 ? new(level, level, 0) : this;

    /// <summary>How much of the new level is visible.</summary>
    internal float ShareAt(uint clock) => From == Level ? 1 : Math.Min(1, ((clock - Start) & Mask) / (float)Milliseconds);
}
