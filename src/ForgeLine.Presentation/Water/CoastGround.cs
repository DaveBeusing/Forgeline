using System.Numerics;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>The ground along the sea: sand on beaches and in shallow water, rock on steep banks, and worn earth at the places for harbours.</summary>
internal static class CoastGround
{
    private const float BeachMeters = 30;

    internal static void Blend(MapCoast coast, float x, float z, Span<float> weights)
    {
        float inland = coast.Inland(x, z);
        if (inland > BeachMeters * 2.5f) return;
        float beach = coast.BeachShare(x, z), bank = coast.BankShare(x, z), harbour = MathF.Max(0, 1 - beach - bank);
        // The edge of the sand runs in and out.
        float edge = inland + (Noise(new Vector2(x, z) / 23) - .5f) * 26 + (Noise(new Vector2(x, z) / 7 + new Vector2(9)) - .5f) * 7;
        float sand = beach * (1 - Smooth(BeachMeters * .7f, BeachMeters * 1.3f, edge));
        float stones = bank * (1 - Smooth(8, 17, edge)), worn = harbour * (1 - Smooth(20, 60, edge)) * .55f;
        // At sea everything turns into sand and then darker where it is deep.
        float sea = Smooth(0, 10, -inland), deep = Smooth(60, 260, -inland);
        Mix(weights, [0, .55f, 0, .05f, .4f], worn * (1 - sea));
        Mix(weights, [0, .05f, 0, .47f, .48f], stones * (1 - sea));
        Mix(weights, [0, .25f, 0, 0, .75f], MathF.Max(sand, sea));
        Mix(weights, [0, .25f, .35f, 0, .4f], deep);
    }

    /// <summary>Grass, dirt, mud, rock and gravel.</summary>
    private static void Mix(Span<float> weights, ReadOnlySpan<float> ground, float share)
    {
        if (share <= 0) return;
        for (int slot = 0; slot < weights.Length; slot++) weights[slot] = weights[slot] * (1 - share) + (slot < ground.Length ? ground[slot] * share : 0);
    }

    private static float Smooth(float from, float to, float value)
    {
        float t = Math.Clamp((value - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static float Noise(Vector2 point)
    {
        int x = (int)MathF.Floor(point.X), z = (int)MathF.Floor(point.Y);
        float u = Smooth(0, 1, point.X - x), v = Smooth(0, 1, point.Y - z);
        return float.Lerp(float.Lerp(Hash(x, z), Hash(x + 1, z), u), float.Lerp(Hash(x, z + 1), Hash(x + 1, z + 1), u), v);

        static float Hash(int x, int z)
        {
            uint hash = unchecked((uint)x * 0x9E3779B1u ^ (uint)z * 0x85EBCA77u ^ 0x434F4153u);
            hash ^= hash >> 15; hash = unchecked(hash * 0x2C1B3C6Du); hash ^= hash >> 12; hash = unchecked(hash * 0x297A2D39u); hash ^= hash >> 15;
            return (hash >> 8) / 16777216f;
        }
    }
}
