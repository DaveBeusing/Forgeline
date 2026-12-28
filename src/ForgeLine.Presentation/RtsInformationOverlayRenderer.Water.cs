using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public sealed partial class RtsInformationOverlayRenderer
{
    private static readonly Vector4 RiverColor = new(.095f, .250f, .275f, 1);

    /// <summary>The river of the map. Every player knows the terrain, so the fog does not hide it.</summary>
    public IReadOnlyList<WaterPoint[]> River { get; set; } = [];

    private void EmitRiver(WaterPoint[] river, HudRect map, in AxisAlignedBounds world, float scale, int width, int height)
    {
        float metersToPixels = map.Width / MathF.Max(1, world.Maximum.X - world.Minimum.X);
        for (int i = 1; i < river.Length; i++)
        {
            WaterPoint from = river[i - 1], to = river[i];
            float thickness = MathF.Max(2 * scale, (from.WidthMeters + to.WidthMeters) / 2 * metersToPixels);
            EmitPixelLine(Place(from, world), Place(to, world), thickness, RiverColor, width, height);
        }

        Vector2 Place(in WaterPoint point, in AxisAlignedBounds bounds)
        {
            Vector2 place = Vector2.Clamp(RtsMinimapModelBuilder.NormalizeWorldPosition(new(point.Position.X, 0, point.Position.Y), bounds), Vector2.Zero, Vector2.One);
            return new(map.X + place.X * map.Width, map.Y + (1 - place.Y) * map.Height);
        }
    }
}
