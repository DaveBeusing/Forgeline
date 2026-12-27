using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>The surface of a river as rows of points across it. The scene depth cuts it off at the banks.</summary>
internal sealed class WaterSurfaceMesh
{
    internal const int Columns = 17, RowsPerPart = 32;
    private const float SunReachMeters = 220, SunStepMeters = 6, SunSoftness = 4;

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Vertex(Vector4 Place, Vector4 Flow)
    {
        internal const int Stride = 32;
    }

    /// <summary>A stretch of the river that is drawn or skipped as a whole.</summary>
    internal readonly record struct Part(int FirstIndex, int IndexCount, AxisAlignedBounds Bounds);

    internal Vertex[] Vertices { get; }
    internal ushort[] Indices { get; }
    internal Part[] Parts { get; }

    internal WaterSurfaceMesh(MapWater water, Vector3 directionToLight)
    {
        ArgumentNullException.ThrowIfNull(water);
        Vector3 light = Vector3.Normalize(directionToLight);
        int rows = water.Rows;
        Vertices = new Vertex[checked(rows * Columns)];
        if (Vertices.Length > ushort.MaxValue) throw new InvalidOperationException("The river is too long for one mesh.");
        for (int row = 0; row < rows; row++)
        {
            float z = water.RowPosition(row);
            WaterPoint middle = water.Course.At(z);
            Vector2 ahead = water.Course.At(z + 6).Position - water.Course.At(z - 6).Position;
            Vector2 flow = (ahead.LengthSquared() < 1e-6f ? Vector2.UnitY : Vector2.Normalize(ahead)) * water.Speed(z);
            for (int column = 0; column < Columns; column++)
            {
                float across = (column / (Columns - 1f) * 2 - 1) * 1.2f, x = middle.Position.X + across * middle.WidthMeters / 2;
                float height = water.SurfaceHeight(x, z);
                // Water is slower at the banks.
                Vector2 speed = flow * (1 - .6f * MathF.Min(1, across * across));
                Vertices[row * Columns + column] = new(new(x, height, z, Sunlight(water.Ground, new(x, height, z), light)), new(speed, water.Foam(x, z), 0));
            }
        }
        var indices = new List<ushort>((rows - 1) * (Columns - 1) * 6);
        var parts = new List<Part>();
        for (int first = 0; first < rows - 1; first += RowsPerPart)
        {
            int last = Math.Min(first + RowsPerPart, rows - 1), start = indices.Count;
            for (int row = first; row < last; row++)
            for (int column = 0; column < Columns - 1; column++)
            {
                int a = row * Columns + column, c = a + Columns;
                indices.AddRange([(ushort)a, (ushort)c, (ushort)(a + 1), (ushort)(a + 1), (ushort)c, (ushort)(c + 1)]);
            }
            Vector3 low = new(float.PositiveInfinity), high = new(float.NegativeInfinity);
            foreach (ref readonly Vertex vertex in Vertices.AsSpan(first * Columns, (last - first + 1) * Columns))
            {
                Vector3 place = new(vertex.Place.X, vertex.Place.Y, vertex.Place.Z);
                (low, high) = (Vector3.Min(low, place), Vector3.Max(high, place));
            }
            parts.Add(new(start, indices.Count - start, new(low, high)));
        }
        Indices = [.. indices];
        Parts = [.. parts];
    }

    /// <summary>The walls of a gorge keep the sun away. The sun of a match stands still, so this is worked out once.</summary>
    internal static float Sunlight(TerrainWorld ground, Vector3 place, Vector3 light)
    {
        float share = 1;
        for (float reach = SunStepMeters; reach < SunReachMeters && share > 0; reach += SunStepMeters)
        {
            Vector3 point = place + light * reach;
            if (!ground.TrySampleHeight(point.X, point.Z, out float height)) break;
            share = MathF.Min(share, (point.Y - height) / (SunSoftness * reach / SunReachMeters * 4) + .5f);
        }
        return Math.Clamp(share, 0, 1);
    }
}
