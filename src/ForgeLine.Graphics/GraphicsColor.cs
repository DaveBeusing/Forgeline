namespace ForgeLine.Graphics;

public readonly record struct GraphicsColor(float Red, float Green, float Blue, float Alpha)
{
    /// <summary>The color is light of the scene. Exposure and tone mapping apply to it like to everything that is drawn.</summary>
    public bool IsSceneLight { get; init; }

    public static GraphicsColor ForgeLineClear => new(0.015f, 0.025f, 0.055f, 1.0f);
}
