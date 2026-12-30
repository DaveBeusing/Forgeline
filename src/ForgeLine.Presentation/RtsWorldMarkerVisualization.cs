using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public static class RtsWorldMarkerVisualization
{
    public static void DrawSelected(
        DebugDraw draw,
        in RenderInstance instance,
        Vector4 color,
        ITerrainQuery? terrain = null,
        float minimumRadius = 1.0f)
    {
        DrawCorners(draw, instance, color, terrain, minimumRadius, hovered: false, foreignOwned: false);
    }

    public static void DrawHover(
        DebugDraw draw,
        in RenderInstance instance,
        Vector4 color,
        ITerrainQuery? terrain = null,
        float minimumRadius = 1.0f,
        bool foreignOwned = false)
    {
        DrawCorners(draw, instance, color, terrain, minimumRadius, hovered: true, foreignOwned);
    }

    // Selected members retain four oriented L-corners. Hover uses diagonal corner
    // notches, with an outward tick for foreign-owned objects. No ellipse is emitted.
    private static void DrawCorners(
        DebugDraw draw,
        in RenderInstance instance,
        Vector4 color,
        ITerrainQuery? terrain,
        float minimumRadius,
        bool hovered,
        bool foreignOwned)
    {
        ArgumentNullException.ThrowIfNull(draw);
        if (!draw.Enabled || (instance.Visibility & RenderVisibilityMask.World) == 0 ||
            !instance.Mesh.IsValid || !instance.Material.IsValid)
            return;

        Vector3 extents = PresentationBounds.ResolveLocalHalfExtents(instance);
        float minimum = float.IsFinite(minimumRadius) ? MathF.Max(0.5f, minimumRadius) : 1f;
        float insetX = MathF.Min(extents.X * 0.6f, MathF.Max(extents.X * 0.28f, minimum * 0.5f));
        float insetZ = MathF.Min(extents.Z * 0.6f, MathF.Max(extents.Z * 0.28f, minimum * 0.5f));

        for (int corner = 0; corner < 4; corner++)
        {
            Vector3 outer = TacticalFootprint.Corner(instance, corner, terrain: terrain);
            if (hovered)
            {
                draw.Line(outer,
                    TacticalFootprint.Corner(instance, corner, insetX, insetZ, terrain), color);
                if (foreignOwned)
                    draw.Line(outer,
                        TacticalFootprint.Corner(instance, corner, -insetX * 0.4f, -insetZ * 0.4f, terrain), color);
            }
            else
            {
                draw.Line(outer,
                    TacticalFootprint.Corner(instance, corner, insetX, 0, terrain), color);
                draw.Line(outer,
                    TacticalFootprint.Corner(instance, corner, 0, insetZ, terrain), color);
            }
        }
    }

    public static void DrawTarget(
        DebugDraw draw,
        Vector3 position,
        bool valid,
        Vector4 validColor,
        Vector4 invalidColor)
    {
        ArgumentNullException.ThrowIfNull(draw);
        Vector4 color = valid ? validColor : invalidColor;
        Vector3 elevated = position + Vector3.UnitY * 0.2f;
        if (valid)
        {
            // The corners of a selection frame, closed around the place, and a cross in the middle.
            DrawFrame(draw, elevated, 5.0f, color);
            draw.Line(elevated - Vector3.UnitX * 1.5f, elevated + Vector3.UnitX * 1.5f, color);
            draw.Line(elevated - Vector3.UnitZ * 1.5f, elevated + Vector3.UnitZ * 1.5f, color);
            return;
        }
        Vector3 diagonal = new(4.0f, 0.0f, 4.0f);
        Vector3 antiDiagonal = new(4.0f, 0.0f, -4.0f);
        draw.Line(elevated - diagonal, elevated + diagonal, color);
        draw.Line(elevated - antiDiagonal, elevated + antiDiagonal, color);
    }

    /// <summary>Four corners around a place on the ground, eight lines.</summary>
    internal static void DrawFrame(DebugDraw draw, Vector3 middle, float half, Vector4 color)
    {
        float arm = half * 0.45f;
        for (int corner = 0; corner < 4; corner++)
        {
            float x = corner is 0 or 3 ? -1 : 1, z = corner < 2 ? -1 : 1;
            Vector3 outer = middle + new Vector3(x * half, 0, z * half);
            draw.Line(outer, outer - Vector3.UnitX * (x * arm), color);
            draw.Line(outer, outer - Vector3.UnitZ * (z * arm), color);
        }
    }

    public static void DrawInvalidFootprint(DebugDraw draw, in AxisAlignedBounds bounds, Vector4 color)
    {
        ArgumentNullException.ThrowIfNull(draw);
        float y = bounds.Maximum.Y + 0.1f;
        draw.Line(new(bounds.Minimum.X, y, bounds.Minimum.Z), new(bounds.Maximum.X, y, bounds.Maximum.Z), color);
        draw.Line(new(bounds.Minimum.X, y, bounds.Maximum.Z), new(bounds.Maximum.X, y, bounds.Minimum.Z), color);
    }
}
