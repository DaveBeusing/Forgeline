namespace ForgeLine.Graphics;

/// <param name="VerticalSync">Each picture waits for the display. Without it, the picture appears at once, where the display allows it.</param>
/// <param name="LowDelay">Prepare only one picture in advance instead of two. Input shows sooner, but the frame rate can fall.</param>
public readonly record struct GraphicsPresentationSettings(bool VerticalSync, bool LowDelay)
{
    /// <summary>Output for displays with a wide range of brightness.</summary>
    public GraphicsHdrSettings Hdr { get; init; }

    /// <summary>Pictures that may wait for the display.</summary>
    public int MaximumLatency => LowDelay ? 1 : 2;
}
