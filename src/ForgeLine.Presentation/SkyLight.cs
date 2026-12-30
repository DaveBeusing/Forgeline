using System.Numerics;

namespace ForgeLine.Presentation;

/// <summary>
/// The sky in the constants of the scene light, see SkyLight.hlsli. Its horizon shares a number with the tone mapping,
/// so no shader needs more constants for it.
/// </summary>
internal static class SkyLight
{
    private const int Steps = 127, SnowSteps = 15, MossSteps = 3;

    /// <summary>Seven bits for the square root of each channel, which a float holds without loss. Zero is no horizon.</summary>
    internal static float Pack(Vector3? horizon)
    {
        if (horizon is not { } color) return 0;
        int code = Root(color.X) | Root(color.Y) << 7 | Root(color.Z) << 14;
        return Math.Max(code, 1);

        static int Root(float value) => (int)MathF.Round(MathF.Sqrt(Math.Clamp(value, 0, 1)) * Steps);
    }

    /// <summary>What lies on everything shares its number with the light from the ground: four bits of snow, two of moss, one of rain.</summary>
    internal static float PackCover(float snow, float moss, bool rain) =>
        MathF.Round(Math.Clamp(snow, 0, 1) * SnowSteps) + 16 * MathF.Round(Math.Clamp(moss, 0, 1) * MossSteps) + (rain ? 64 : 0);
}
