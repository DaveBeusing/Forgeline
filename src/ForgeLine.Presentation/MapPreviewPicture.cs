using System.Numerics;

namespace ForgeLine.Presentation;

/// <summary>A straight piece of a road or a river. Positions and the width are parts of the map side.</summary>
public readonly record struct MapPreviewLine(Vector2 From, Vector2 To, float Width, Vector4 Color);
/// <summary>A square sign. A start carries the number of its player.</summary>
public readonly record struct MapPreviewMark(Vector2 Position, float Size, Vector4 Color, string Label = "");

/// <summary>
/// The picture of a finished map before the match. It lies like the minimap: x to the right, z down.
/// The ground is a square raster, everything else lies over it as lines and marks.
/// </summary>
public sealed class MapPreviewPicture
{
    public const int Side = 80;
    private readonly Vector4[] _ground;

    public MapPreviewPicture(Vector4[] ground, IReadOnlyList<MapPreviewLine> lines, IReadOnlyList<MapPreviewMark> marks)
    {
        ArgumentNullException.ThrowIfNull(ground);
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(marks);
        if (ground.Length != Side * Side) throw new ArgumentException("The ground of a map preview has a fixed size.", nameof(ground));
        _ground = [.. ground];
        Lines = [.. lines];
        Marks = [.. marks];
    }

    public ReadOnlySpan<Vector4> Ground => _ground;
    public IReadOnlyList<MapPreviewLine> Lines { get; }
    public IReadOnlyList<MapPreviewMark> Marks { get; }
}

/// <summary>The place for the picture of a map beside the rows, with or without a picture.</summary>
public readonly record struct MapPreviewView(MapPreviewPicture? Picture, string Hint, IReadOnlyList<(string Name, Vector4 Color)> Legend);
