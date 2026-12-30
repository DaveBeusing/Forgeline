using System.Numerics;
using System.Runtime.InteropServices;

namespace ForgeLine.Graphics;

/// <summary>
/// One entry of the shared material table. Shaders find it by its number, so one draw call can show many materials.
/// Disposing gives the number back when the last frame that may read it is finished.
/// </summary>
public interface IGraphicsMaterial : IDisposable
{
    /// <summary>Number of the entry. Put it into the instance data of a draw.</summary>
    int Index { get; }

    GraphicsMaterialDescription Description { get; }

    /// <summary>Changes the entry from the next frame on, for example when better textures have been loaded.</summary>
    void Update(GraphicsMaterialDescription description);
}

/// <summary>The textures and numbers of a surface. The material does not own the textures; they have to outlive it.</summary>
public sealed record GraphicsMaterialDescription(
    IGraphicsTexture BaseColor, IGraphicsTexture Normal, IGraphicsTexture Orm, IGraphicsTexture Emissive)
{
    public Vector2 UvScale { get; init; } = Vector2.One;
    public Vector2 UvOffset { get; init; }
    public float Roughness { get; init; } = 1;
    public float Metallic { get; init; }
    public float EmissiveStrength { get; init; }
    /// <summary>The alpha of the base color tells the own color from the color of the team, and the surface is opaque.</summary>
    public bool TeamColor { get; init; }
    /// <summary>Names the fine texture of each cell of the surface, or null. FineSurface.hlsli tells how.</summary>
    public IGraphicsTexture? FineSurfaces { get; init; }

    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(BaseColor);
        ArgumentNullException.ThrowIfNull(Normal);
        ArgumentNullException.ThrowIfNull(Orm);
        ArgumentNullException.ThrowIfNull(Emissive);
        if (!float.IsFinite(UvScale.X + UvScale.Y + UvOffset.X + UvOffset.Y + Roughness + Metallic + EmissiveStrength))
            throw new ArgumentException("The numbers of a material must be finite.");
    }
}

/// <summary>How the table looks in graphics memory. It matches the struct in MaterialTable.hlsli.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct GraphicsMaterialEntry(
    uint BaseColor, uint Normal, uint Orm, uint Emissive,
    Vector2 UvScale, float Roughness, float Metallic,
    float EmissiveStrength, Vector2 UvOffset, uint Look = 0)
{
    internal const int SizeInBytes = 48;
}

/// <summary>For devices without a table, which draw nothing: it only remembers the description.</summary>
internal sealed class DetachedGraphicsMaterial(GraphicsMaterialDescription description) : IGraphicsMaterial
{
    public int Index => 0;
    public GraphicsMaterialDescription Description { get; private set; } = description;
    public void Update(GraphicsMaterialDescription description) => Description = description;
    public void Dispose() { }
}
