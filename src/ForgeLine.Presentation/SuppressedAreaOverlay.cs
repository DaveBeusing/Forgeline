using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>Draws the circle that shots of a suppress area order land in, for selected units and while the player aims.</summary>
public static class SuppressedAreaOverlay
{
    public const int MaximumAreas = 32;
    private const int Segments = 40;
    private static readonly Vector4 Color = new(1, .58f, .2f, .95f);

    public static void DrawPreview(DebugDraw draw, ITerrainQuery terrain, Vector3 center) => Draw(draw, terrain, center);

    /// <summary>Returns how many different areas were drawn. Units with the same order share one circle.</summary>
    public static int DrawOrders(DebugDraw draw, ITerrainQuery terrain, PresentationSnapshot? snapshot,
        IReadOnlyCollection<EntityId>? selection)
    {
        if (snapshot?.SelectedOrders is not { } orders || orders.Tick != snapshot.Tick ||
            !orders.MatchesSelection(snapshot.SessionId, selection)) return 0;
        Span<Vector3> drawn = stackalloc Vector3[MaximumAreas];
        int count = 0;
        foreach (ref readonly SelectedUnitOrderView order in orders.Orders)
        {
            if (order.Kind != SelectedUnitOrderKind.SuppressArea || !order.HasTarget || drawn[..count].Contains(order.Target)) continue;
            Draw(draw, terrain, order.Target);
            drawn[count++] = order.Target;
            if (count == MaximumAreas) break;
        }
        return count;
    }

    private static void Draw(DebugDraw draw, ITerrainQuery terrain, Vector3 center)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(terrain);
        Vector3 Point(int index, float radius)
        {
            (float sin, float cos) = MathF.SinCos(index % Segments / (float)Segments * MathF.Tau);
            float x = center.X + cos * radius, z = center.Z + sin * radius;
            return new(x, (terrain.TrySampleHeight(x, z, out float height) ? height : center.Y) + .3f, z);
        }
        for (int index = 0; index < Segments; index++)
        {
            draw.Line(Point(index, SuppressiveFire.AreaRadiusMeters), Point(index + 1, SuppressiveFire.AreaRadiusMeters), Color);
            // Short inward marks tell this circle from range and selection circles without color.
            if (index % 5 == 0) draw.Line(Point(index, SuppressiveFire.AreaRadiusMeters), Point(index, SuppressiveFire.AreaRadiusMeters * .8f), Color);
        }
        // Beside the circle, so the impacts stay visible.
        draw.Label(Point(Segments / 4, SuppressiveFire.AreaRadiusMeters + 6),
            string.Create(CultureInfo.InvariantCulture, $"SUPPRESS {SuppressiveFire.AreaRadiusMeters:0} M"), Color);
    }
}
