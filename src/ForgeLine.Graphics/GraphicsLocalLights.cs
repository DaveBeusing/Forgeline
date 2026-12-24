using System.Numerics;
using System.Runtime.InteropServices;

namespace ForgeLine.Graphics;

/// <summary>Limit for small lights such as fires and muzzle flashes. They share the directional shadow receiver binding.</summary>
public readonly record struct GraphicsLocalLightSettings(int Capacity)
{
    public const int MaximumLights = 128;
    public const int GridSize = 32;
    public const int LightsPerCell = 8;

    public bool Enabled => Capacity > 0;

    public void Validate()
    {
        if (Capacity is < 0 or > MaximumLights) throw new ArgumentOutOfRangeException(nameof(Capacity));
    }
}

/// <summary>Light that fades to zero at its radius. Color is the irradiance at the center in scene units.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct GraphicsLocalLight(Vector3 Position, float Radius, Vector3 Color, float Reserved = 0);

/// <summary>
/// Lights of one frame and the ground grid that tells a pixel which of them can reach it.
/// The layout matches the light block behind the shadow frame constants.
/// </summary>
public sealed class GraphicsLocalLightFrame
{
    internal const int HeaderBytes = 16;
    internal const int CellBytes = GraphicsLocalLightSettings.GridSize * GraphicsLocalLightSettings.GridSize * GraphicsLocalLightSettings.LightsPerCell;
    internal const int LightBytes = 32;
    /// <summary>Size of the light block in the frame constants.</summary>
    public const int ByteCount = HeaderBytes + CellBytes + LightBytes * GraphicsLocalLightSettings.MaximumLights;

    private readonly byte[] _cells = new byte[CellBytes];
    private readonly GraphicsLocalLight[] _lights = new GraphicsLocalLight[GraphicsLocalLightSettings.MaximumLights];

    public int Count { get; private set; }
    public Vector2 Origin { get; private set; }
    public float CellSizeMeters { get; private set; }
    public ReadOnlySpan<GraphicsLocalLight> Lights => _lights.AsSpan(0, Count);

    /// <summary>Light numbers plus one per cell, eight per cell; 0 marks an empty place.</summary>
    public ReadOnlySpan<byte> Cells => _cells;

    public void Begin(Vector2 origin, float cellSizeMeters)
    {
        if (!float.IsFinite(origin.X) || !float.IsFinite(origin.Y)) throw new ArgumentOutOfRangeException(nameof(origin));
        if (!float.IsFinite(cellSizeMeters) || cellSizeMeters <= 0) throw new ArgumentOutOfRangeException(nameof(cellSizeMeters));
        Count = 0;
        Origin = origin;
        CellSizeMeters = cellSizeMeters;
        Array.Clear(_cells);
    }

    /// <summary>Adds a light to every cell that it touches. The caller makes sure that these cells have room.</summary>
    public void Add(in GraphicsLocalLight light)
    {
        if (Count == _lights.Length) throw new InvalidOperationException("The local light limit is reached.");
        if (!float.IsFinite(light.Position.LengthSquared()) || !float.IsFinite(light.Radius) || light.Radius <= 0 ||
            !float.IsFinite(light.Color.LengthSquared()) || light.Color.X < 0 || light.Color.Y < 0 || light.Color.Z < 0)
            throw new ArgumentException("A local light needs a finite position, a positive radius and a non-negative color.", nameof(light));
        _lights[Count++] = light;
        var (minimum, maximum) = Range(light);
        for (int z = minimum.Z; z <= maximum.Z; z++)
        for (int x = minimum.X; x <= maximum.X; x++)
        {
            if (!Touches(light, x, z)) continue;
            Span<byte> cell = _cells.AsSpan((z * GraphicsLocalLightSettings.GridSize + x) * GraphicsLocalLightSettings.LightsPerCell, GraphicsLocalLightSettings.LightsPerCell);
            int free = cell.IndexOf((byte)0);
            if (free < 0) throw new InvalidOperationException("A local light cell is full.");
            cell[free] = (byte)Count;
        }
    }

    public ((int X, int Z) Minimum, (int X, int Z) Maximum) Range(in GraphicsLocalLight light) =>
        ((Cell(light.Position.X - light.Radius - Origin.X), Cell(light.Position.Z - light.Radius - Origin.Y)),
         (Cell(light.Position.X + light.Radius - Origin.X), Cell(light.Position.Z + light.Radius - Origin.Y)));

    public bool Touches(in GraphicsLocalLight light, int x, int z)
    {
        Vector2 low = Origin + new Vector2(x, z) * CellSizeMeters;
        Vector2 center = new(light.Position.X, light.Position.Z);
        return Vector2.DistanceSquared(center, Vector2.Clamp(center, low, low + new Vector2(CellSizeMeters))) <= light.Radius * light.Radius;
    }

    internal void CopyTo(Span<byte> destination)
    {
        MemoryMarshal.Write(destination, new Vector4(Origin, Count == 0 ? 0 : 1 / CellSizeMeters, Count));
        _cells.CopyTo(destination[HeaderBytes..]);
        MemoryMarshal.AsBytes<GraphicsLocalLight>(_lights).CopyTo(destination[(HeaderBytes + CellBytes)..]);
    }

    private int Cell(float offset) => (int)Math.Clamp(MathF.Floor(offset / CellSizeMeters), 0, GraphicsLocalLightSettings.GridSize - 1);
}

public readonly record struct GraphicsLocalLightDiagnostics(int Capacity, int SubmittedLights);
