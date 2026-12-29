using System.Numerics;

namespace ForgeLine.Graphics;

/// <summary>
/// Clouds that move over the map in one frame. <see cref="Offset"/> tells how far the wind has moved the cloud map, in
/// shares of its size. <see cref="Shadow"/> is the share of the sun that the middle of a cloud takes away.
/// </summary>
public readonly record struct GraphicsCloudFrame(Vector2 Offset, float Shadow)
{
    /// <summary>The cloud map repeats after this distance.</summary>
    public const float TileMeters = 3200;
    /// <summary>Height of the clouds, the same as in Clouds.hlsli.</summary>
    public const float HeightMeters = 600;
    /// <summary>A darker shadow would look like a part of the ground.</summary>
    public const float MostShadow = .4f;

    public void Validate()
    {
        if (!float.IsFinite(Offset.X) || !float.IsFinite(Offset.Y) || Offset.X is < 0 or >= 1 || Offset.Y is < 0 or >= 1)
            throw new ArgumentOutOfRangeException(nameof(Offset));
        if (!float.IsFinite(Shadow) || Shadow is < 0 or > MostShadow) throw new ArgumentOutOfRangeException(nameof(Shadow));
    }

    /// <summary>The four numbers that every shader with clouds reads.</summary>
    public Vector4 ShaderValues => new(Offset, Shadow, 1 / TileMeters);
}
