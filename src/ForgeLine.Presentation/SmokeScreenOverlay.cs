using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Draws the edge of every smoke cloud that the player sees. It is the exact limit of what blocks sight and is
/// independent of the particle quality.
/// </summary>
public static class SmokeScreenOverlay
{
    private const int Segments = 32;
    private static readonly Vector4 Color = ForgeLineUiPalette.TextSecondary with { W = .6f };

    /// <summary>Returns the number of drawn clouds.</summary>
    public static int Draw(DebugDraw draw, ITerrainQuery terrain, PresentationSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(terrain);
        int count = 0;
        if (snapshot is null) return count;
        foreach (InstanceCore instance in snapshot.Instances.Cores)
        {
            if (instance.VfxFeature.Kind != VfxEffectKind.SmokeScreen) continue;
            Vector3 center = instance.Transform.Position, previous = Point(0);
            for (int index = 1; index <= Segments; index++)
            {
                Vector3 next = Point(index);
                draw.Line(previous, next, Color);
                previous = next;
            }
            count++;

            Vector3 Point(int index)
            {
                (float sin, float cos) = MathF.SinCos(index % Segments / (float)Segments * MathF.Tau);
                float x = center.X + cos * instance.Transform.Scale.X, z = center.Z + sin * instance.Transform.Scale.X;
                return new(x, (terrain.TrySampleHeight(x, z, out float height) ? height : center.Y) + .3f, z);
            }
        }
        return count;
    }
}
