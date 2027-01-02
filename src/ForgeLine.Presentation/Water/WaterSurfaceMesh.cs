using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>The surface of a river as rows of points across it. The scene depth cuts it off at the banks.</summary>
internal sealed class WaterSurfaceMesh
{
    internal const int Columns = 17, RowsPerPart = 32;
    private const float SunReachMeters = 220, SunStepMeters = 6, SunSoftness = 4, SwellSpeed = 1.1f;

    [StructLayout(LayoutKind.Sequential)]
    /// <param name="Flow">Speed of the water, foam, and haze. Foam of minus one marks the sea, which has a swell and breaks at the shore.</param>
    internal readonly record struct Vertex(Vector4 Place, Vector4 Flow)
    {
        internal const int Stride = 32;
    }

    /// <summary>A stretch of the river that is drawn or skipped as a whole.</summary>
    internal readonly record struct Part(int FirstIndex, int IndexCount, AxisAlignedBounds Bounds);

    internal Vertex[] Vertices { get; }
    internal ushort[] Indices { get; }
    internal Part[] Parts { get; }

    internal WaterSurfaceMesh(MapWater water, Vector3 directionToLight, LandscapeBelt? belt = null)
    {
        ArgumentNullException.ThrowIfNull(water);
        Vector3 light = Vector3.Normalize(directionToLight);
        if (water.Sheet is { } sheet)
        {
            (Vertices, Indices, Parts) = CreateSheet(water, sheet, light, belt);
            return;
        }
        float[] places = [.. Rows(water, belt)];
        int rows = places.Length;
        Vertices = new Vertex[checked(rows * Columns)];
        if (Vertices.Length > ushort.MaxValue) throw new InvalidOperationException("The river is too long for one mesh.");
        for (int row = 0; row < rows; row++)
        {
            float z = places[row];
            bool outside = belt is not null && (z < water.RowPosition(0) || z > water.RowPosition(water.Rows - 1));
            WaterPoint Middle(float at) => belt?.RiverMiddle(water, at) ?? water.Course.At(at);
            WaterPoint middle = Middle(z);
            Vector2 ahead = Middle(z + 6).Position - Middle(z - 6).Position;
            Vector2 flow = (ahead.LengthSquared() < 1e-6f ? Vector2.UnitY : Vector2.Normalize(ahead)) * water.Speed(z);
            for (int column = 0; column < Columns; column++)
            {
                float across = (column / (Columns - 1f) * 2 - 1) * 1.2f, x = middle.Position.X + across * middle.WidthMeters / 2;
                float height = outside ? belt!.RiverLevel(water, z) : water.SurfaceHeight(x, z);
                // Water is slower at the banks.
                Vector2 speed = flow * (1 - .6f * MathF.Min(1, across * across));
                Vertices[row * Columns + column] = new(new(x, height, z, Sunlight(water.Ground, new(x, height, z), light)), new(speed, water.Foam(x, z), outside ? belt!.Haze(x, z) : 0));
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

    /// <summary>
    /// Level squares wherever a real place has water, and rows across the river beyond the border of the map. The ground cuts all of them
    /// off at the banks.
    /// </summary>
    private static (Vertex[], ushort[], Part[]) CreateSheet(MapWater water, PlaceWaterSheet sheet, Vector3 light, LandscapeBelt? belt)
    {
        const int stretch = PlaceWaterSheet.StretchMeters;
        int cell = 8;
        while (sheet.CountSquares(cell) > ushort.MaxValue / 2) cell *= 2;
        var vertices = new List<Vertex>();
        var indices = new List<ushort>();
        var parts = new List<Part>();
        int beyond = belt is null ? 0 : sheet.Beyond;
        for (int top = -beyond; top < sheet.Height + beyond; top += stretch)
            for (int left = -beyond; left < sheet.Width + beyond; left += stretch)
            {
                int first = indices.Count, firstVertex = vertices.Count;
                var corners = new Dictionary<(int, int, float), ushort>();
                for (int z = top; z < top + stretch; z += cell)
                    for (int x = left; x < left + stretch; x += cell)
                    {
                        if (sheet.LevelOfSquare(x, z, cell) is not { } level) continue;
                        ushort a = Corner(x, z, level), b = Corner(x + cell, z, level), c = Corner(x, z + cell, level), d = Corner(x + cell, z + cell, level);
                        indices.AddRange([a, c, b, b, c, d]);
                    }
                Close(first, firstVertex);

                ushort Corner(int x, int z, float level)
                {
                    if (corners.TryGetValue((x, z, level), out ushort known)) return known;
                    WaterPoint middle = water.Course.At(z);
                    // Only the river runs. Its speed falls toward the banks.
                    float across = MathF.Abs(x - middle.Position.X) / (middle.WidthMeters / 2);
                    Vector2 ahead = water.Course.At(z + 16).Position - water.Course.At(z - 16).Position;
                    Vector2 flow = across > 1.1f || !sheet.Flows(x, z) ? default : Vector2.Normalize(ahead) * water.Speed(z) * (1 - .6f * MathF.Min(1, across * across));
                    // At sea only the waves move, toward the land.
                    if (water.Coast is { } coast) flow = new(0, coast.South ? -SwellSpeed : SwellSpeed);
                    corners.Add((x, z, level), known = checked((ushort)vertices.Count));
                    vertices.Add(new(new(x, level, z, Sunlight(water.Ground, new(x, level, z), light)), new(flow, water.Coast is null ? 0 : -1, beyond > 0 ? belt!.Haze(x, z) : 0)));
                    return known;
                }
            }
        if (belt is not null && !water.Course.IsStill)
            foreach (bool south in (ReadOnlySpan<bool>)[true, false])
            {
                const int step = 16;
                int rows = (int)(belt.Reach / step) + 1;
                for (int start = 0; start < rows - 1; start += RowsPerPart)
                {
                    int last = Math.Min(start + RowsPerPart, rows - 1), first = indices.Count, firstVertex = vertices.Count;
                    for (int row = start; row <= last; row++)
                    {
                        float z = south ? -row * step : sheet.Height + row * step;
                        WaterPoint middle = belt.RiverMiddle(water, z);
                        Vector2 flow = Vector2.Normalize(belt.RiverMiddle(water, z + 6).Position - belt.RiverMiddle(water, z - 6).Position) * water.Speed(z);
                        for (int column = 0; column < Columns; column++)
                        {
                            float across = (column / (Columns - 1f) * 2 - 1) * 1.1f, x = middle.Position.X + across * middle.WidthMeters / 2, height = belt.RiverLevel(water, z);
                            vertices.Add(new(new(x, height, z, 1), new(flow * (1 - .6f * MathF.Min(1, across * across)), 0, belt.Haze(x, z))));
                        }
                        if (row == start) continue;
                        for (int column = 0; column < Columns - 1; column++)
                        {
                            int c = vertices.Count - Columns + column, a = c - Columns;
                            indices.AddRange([(ushort)a, (ushort)c, (ushort)(a + 1), (ushort)(a + 1), (ushort)c, (ushort)(c + 1)]);
                        }
                    }
                    Close(first, firstVertex);
                }
            }
        return ([.. vertices], [.. indices], [.. parts]);

        void Close(int first, int firstVertex)
        {
            if (indices.Count == first) return;
            if (vertices.Count > ushort.MaxValue) throw new InvalidOperationException("The place has too much water for one mesh.");
            Vector3 low = new(float.PositiveInfinity), high = new(float.NegativeInfinity);
            for (int i = firstVertex; i < vertices.Count; i++)
            {
                Vector3 place = new(vertices[i].Place.X, vertices[i].Place.Y, vertices[i].Place.Z);
                (low, high) = (Vector3.Min(low, place), Vector3.Max(high, place));
            }
            parts.Add(new(first, indices.Count - first, new(low, high)));
        }
    }

    private static IEnumerable<float> Rows(MapWater water, LandscapeBelt? belt)
    {
        const float step = 16;
        int beyond = belt is null ? 0 : (int)(belt.Reach / step);
        float south = water.RowPosition(0), north = water.RowPosition(water.Rows - 1);
        for (int i = beyond; i > 0; i--) yield return south - i * step;
        for (int row = 0; row < water.Rows; row++) yield return water.RowPosition(row);
        for (int i = 1; i <= beyond; i++) yield return north + i * step;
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
