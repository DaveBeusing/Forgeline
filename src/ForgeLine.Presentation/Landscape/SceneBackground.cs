using System.Numerics;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>What is seen where nothing is drawn: the haze in which the country around a map disappears.</summary>
public static class SceneBackground
{
    /// <param name="haze">Color of the atmosphere. It has the unit of the light in the scene.</param>
    public static GraphicsColor Create(IGraphicsPipelineFactory graphics, Vector3 haze, in SceneLightingSettings lighting)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        if (!graphics.SceneOutput.Enabled) haze = Displayed(haze, lighting);
        return new(haze.X, haze.Y, haze.Z, 1) { IsSceneLight = graphics.SceneOutput.Enabled };
    }

    /// <summary>The same steps as at the end of PbrLighting.hlsli, for materials that write directly to the screen.</summary>
    private static Vector3 Displayed(Vector3 color, in SceneLightingSettings lighting)
    {
        color *= lighting.Exposure;
        if (lighting.ToneMapping == SceneToneMappingMode.AcesFitted)
            color = color * (2.51f * color + new Vector3(.03f)) / (color * (2.43f * color + new Vector3(.59f)) + new Vector3(.14f));
        color = Vector3.Clamp(color, Vector3.Zero, Vector3.One);
        return new(Encode(color.X), Encode(color.Y), Encode(color.Z));

        static float Encode(float value) => value <= .0031308f ? value * 12.92f : 1.055f * MathF.Pow(value, 1 / 2.4f) - .055f;
    }
}
