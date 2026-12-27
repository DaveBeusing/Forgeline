using System.Numerics;
using System.Runtime.InteropServices;

namespace ForgeLine.Presentation;

/// <summary>
/// The blades of one patch. Their places follow a sequence whose every beginning covers the patch evenly, so drawing
/// only the first blades thins the patch out without holes. All levels of detail share the same places.
/// </summary>
internal sealed class GroundCoverMesh
{
    internal const int VertexStride = 32;

    /// <param name="Rows">Heights of the pairs of vertices from root to top, as a share of the blade.</param>
    private GroundCoverMesh(int blades, ReadOnlySpan<float> rows)
    {
        // Each pair of rows is a rectangle of two triangles.
        IndicesPerBlade = (rows.Length - 1) * 6;
        Vertices = new Vertex[blades * rows.Length * 2];
        Indices = new uint[blades * IndicesPerBlade];
        int vertex = 0, index = 0;
        for (int blade = 0; blade < blades; blade++)
        {
            Vector2 place = Place(blade);
            (float first, float second, float third) = (Random(blade, 0), Random(blade, 1), Random(blade, 2));
            for (int row = 0; row < rows.Length; row++)
            {
                if (row > 0)
                {
                    uint at = (uint)vertex;
                    foreach (uint corner in (ReadOnlySpan<uint>)[at - 2, at - 1, at, at, at - 1, at + 1]) Indices[index++] = corner;
                }
                foreach (float side in (ReadOnlySpan<float>)[-1, 1])
                    Vertices[vertex++] = new(new(place.X, place.Y, blade, first), new(side, rows[row], second, third));
            }
        }
    }

    internal Vertex[] Vertices { get; }
    internal uint[] Indices { get; }
    internal int IndicesPerBlade { get; }

    internal static GroundCoverMesh Near(int blades) => new(blades, [0, .4f, .72f, 1]);
    internal static GroundCoverMesh Middle(int blades) => new(blades, [0, .6f, 1]);
    internal static GroundCoverMesh Far(int blades) => new(blades, [0, 1]);

    /// <summary>Additive recurrence with the plastic number, which spreads any number of points evenly over a square.</summary>
    internal static Vector2 Place(int blade) => new(Fraction(.5 + blade * .7548776662466927), Fraction(.5 + blade * .5698402909980532));

    private static float Random(int blade, uint channel)
    {
        uint hash = unchecked((uint)blade * 0x9E3779B1u ^ (channel + 1) * 0x85EBCA77u);
        hash ^= hash >> 15; hash = unchecked(hash * 0x2C1B3C6Du);
        hash ^= hash >> 12; hash = unchecked(hash * 0x297A2D39u);
        return ((hash ^ hash >> 15) >> 8) / 16777216f;
    }

    private static float Fraction(double value) => (float)(value - Math.Floor(value));

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Vertex(Vector4 PlaceIndexRandom, Vector4 SideHeightRandom);
}
