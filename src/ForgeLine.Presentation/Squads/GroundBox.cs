using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation.Squads;

/// <summary>A rectangle on the ground plan (x, z) that may be turned: a wall, a house or a trench.</summary>
/// <param name="Across">Direction of its first side. The second side is a quarter turn further.</param>
/// <param name="Half">Half the length of both sides. Nothing is left of a box without a size.</param>
internal readonly record struct GroundBox(Vector2 Middle, Vector2 Across, Vector2 Half)
{
    internal Vector2 Ahead => new(-Across.Y, Across.X);
    internal bool IsEmpty => Half.X <= 0 || Half.Y <= 0;
    /// <summary>From the middle to the farthest corner, along the axes of the map.</summary>
    internal Vector2 Extent => Vector2.Abs(Across) * Half.X + Vector2.Abs(Ahead) * Half.Y;

    internal static GroundBox Of(in AxisAlignedBounds bounds)
    {
        Vector3 middle = (bounds.Minimum + bounds.Maximum) * .5f, half = (bounds.Maximum - bounds.Minimum) * .5f;
        return new(new(middle.X, middle.Z), Vector2.UnitX, new(half.X, half.Z));
    }

    internal static GroundBox Of(in WorldTransform place)
    {
        Vector3 across = Vector3.Transform(Vector3.UnitX, place.Rotation);
        var flat = new Vector2(across.X, across.Z);
        return new(new(place.Position.X, place.Position.Z), flat.LengthSquared() > 1e-4f ? Vector2.Normalize(flat) : Vector2.UnitX,
            new Vector2(MathF.Abs(place.Scale.X), MathF.Abs(place.Scale.Z)) * .5f);
    }

    /// <summary>The walls of a house, which stand at any angle to the axes of the map.</summary>
    internal static GroundBox Of(in SettlementObject house)
    {
        SettlementModel model = SettlementCatalog.Models[house.Model];
        (float sine, float cosine) = MathF.SinCos(house.YawCentidegrees * (MathF.PI / 18000));
        // The catalog and the map count in thousandths, and so does the scale of an object.
        float scale = house.ScalePermille * .5e-6f;
        return new(new(house.X * .001f, house.Z * .001f), new(cosine, -sine), new Vector2(model.Width, model.Depth) * scale);
    }

    internal Vector2 ToLocal(Vector2 position)
    {
        Vector2 way = position - Middle;
        return new(Vector2.Dot(way, Across), Vector2.Dot(way, Ahead));
    }

    internal Vector2 ToWorld(Vector2 local) => Middle + Across * local.X + Ahead * local.Y;
}
