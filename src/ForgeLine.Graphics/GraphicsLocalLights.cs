using System.Numerics;
using System.Runtime.InteropServices;

namespace ForgeLine.Graphics;

/// <summary>Limits for small lights such as fires and muzzle flashes. They share the directional shadow receiver binding.</summary>
/// <param name="Capacity">Lights in one picture.</param>
/// <param name="Shadows">Lights in one picture that cast shadows.</param>
public readonly record struct GraphicsLocalLightSettings(int Capacity, int Shadows = 0)
{
    public const int MaximumLights = 1024;
    public const int MaximumShadows = 8;

    public bool Enabled => Capacity > 0;

    /// <summary>Marks on the ground and on walls that are drawn one by one. Far ones are in textures of the ground.</summary>
    public int Marks { get; init; }
    /// <summary>Textures of the ground with all marks of a square of the map.</summary>
    public int MarkTextures { get; init; }

    /// <summary>Lights and marks stand in one buffer. Whatever reads one of them has it.</summary>
    public bool HasLists => Enabled || Marks > 0;

    public void Validate()
    {
        if (Capacity is < 0 or > MaximumLights) throw new ArgumentOutOfRangeException(nameof(Capacity));
        if (Shadows is < 0 or > MaximumShadows) throw new ArgumentOutOfRangeException(nameof(Shadows));
        if (Marks is < 0 or > GraphicsSurfaceMarks.MaximumMarks) throw new ArgumentOutOfRangeException(nameof(Marks));
        if (MarkTextures is < 0 or > 1024) throw new ArgumentOutOfRangeException(nameof(MarkTextures));
    }
}

/// <summary>Light that fades to zero at its radius. Color is the irradiance at the center in scene units.</summary>
/// <param name="Shadow">Set by <see cref="GraphicsLocalLightFrame.AddShadow"/>.</param>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct GraphicsLocalLight(Vector3 Position, float Radius, Vector3 Color, float Shadow = 0);

/// <summary>An upright box that stops the light of one light.</summary>
/// <param name="Side">Direction of the first side on the ground, with a length of one.</param>
/// <param name="HalfSides">Half the length along that side and across it.</param>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct GraphicsLightBlocker(Vector3 Center, float HalfHeight, Vector2 Side, Vector2 HalfSides);

/// <summary>
/// Lights of one frame. The picture is divided into clusters: tiles, and slices by distance. Each has one bit per light,
/// so a cluster never runs out of places. The layout matches LocalLightFrame.hlsli.
/// </summary>
public sealed class GraphicsLocalLightFrame
{
    public const int TilesX = 32, TilesY = 16, Slices = 16;
    public const int BlockersPerLight = 16;
    internal const int ClusterCount = TilesX * TilesY * Slices;
    internal const int WordsPerCluster = GraphicsLocalLightSettings.MaximumLights / 32 + 1;
    internal const int LightBytes = GraphicsLocalLightSettings.MaximumLights * 32;
    internal const int BlockerBytes = GraphicsLocalLightSettings.MaximumShadows * (4 + BlockersPerLight * 32);
    internal const int MarkOffset = LightBytes + BlockerBytes;
    /// <summary>What the processor writes in every frame.</summary>
    internal const int UploadBytes = MarkOffset + GraphicsSurfaceMarks.ByteCount;
    internal const int ClusterBytes = ClusterCount * WordsPerCluster * 4;
    internal const int ByteCount = UploadBytes + 2 * ClusterBytes;
    internal const int HeaderBytes = 80, DispatchBytes = HeaderBytes + 16;

    private readonly GraphicsLocalLight[] _lights = new GraphicsLocalLight[GraphicsLocalLightSettings.MaximumLights];
    private readonly int[] _blockerCounts = new int[GraphicsLocalLightSettings.MaximumShadows];
    private readonly GraphicsLightBlocker[] _blockers = new GraphicsLightBlocker[GraphicsLocalLightSettings.MaximumShadows * BlockersPerLight];
    private Matrix4x4 _view = Matrix4x4.Identity;

    public int Count { get; private set; }
    public int ShadowCount { get; private set; }
    public ReadOnlySpan<GraphicsLocalLight> Lights => _lights.AsSpan(0, Count);
    public GraphicsSurfaceMarks Marks { get; } = new();

    /// <param name="viewProjection">World to picture. The last component has to be the distance along the view.</param>
    public void Begin(in Matrix4x4 viewProjection)
    {
        Matrix4x4 view = viewProjection;
        foreach (float value in MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(ref view, 1)))
            if (!float.IsFinite(value)) throw new ArgumentException("The view of the lights must be finite.", nameof(viewProjection));
        Count = ShadowCount = 0;
        Marks.Clear();
        _view = viewProjection;
    }

    /// <summary>Adds a light and returns its number.</summary>
    public int Add(in GraphicsLocalLight light)
    {
        if (Count == _lights.Length) throw new InvalidOperationException("The local light limit is reached.");
        if (!float.IsFinite(light.Position.LengthSquared()) || !float.IsFinite(light.Radius) || light.Radius <= 0 ||
            !float.IsFinite(light.Color.LengthSquared()) || light.Color.X < 0 || light.Color.Y < 0 || light.Color.Z < 0)
            throw new ArgumentException("A local light needs a finite position, a positive radius and a non-negative color.", nameof(light));
        _lights[Count] = light with { Shadow = 0 };
        return Count++;
    }

    public void AddShadow(int light, float strength, ReadOnlySpan<GraphicsLightBlocker> blockers)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(light);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(light, Count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(blockers.Length, BlockersPerLight, nameof(blockers));
        if (!(strength is > 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(strength));
        if (ShadowCount == GraphicsLocalLightSettings.MaximumShadows) throw new InvalidOperationException("The limit of lights with shadows is reached.");
        if (_lights[light].Shadow != 0) throw new InvalidOperationException("This light has a shadow already.");
        blockers.CopyTo(_blockers.AsSpan(ShadowCount * BlockersPerLight));
        _blockerCounts[ShadowCount] = blockers.Length;
        // A share too small to change the number would point to the list before.
        _lights[light] = _lights[light] with { Shadow = ShadowCount + MathF.Max(strength, 1e-4f) };
        ShadowCount++;
    }

    private PictureClusters Clusters => new(_view, MemoryMarshal.Cast<GraphicsLocalLight, float>(Lights), 8);

    internal void WriteHeader(Span<float> destination)
    {
        PictureClusters clusters = Clusters;
        MemoryMarshal.Cast<float, Matrix4x4>(destination[..16])[0] = _view;
        (destination[16], destination[17], destination[18], destination[19]) = (clusters.Scale, 1 / clusters.Nearest, Count, Marks.Any ? 1 : 0);
    }

    internal void WriteLists(Span<byte> destination)
    {
        MemoryMarshal.AsBytes<GraphicsLocalLight>(Lights).CopyTo(destination);
        Span<byte> blockers = destination[LightBytes..];
        MemoryMarshal.AsBytes<int>(_blockerCounts.AsSpan(0, ShadowCount)).CopyTo(blockers);
        MemoryMarshal.AsBytes<GraphicsLightBlocker>(_blockers.AsSpan(0, ShadowCount * BlockersPerLight)).CopyTo(blockers[(4 * GraphicsLocalLightSettings.MaximumShadows)..]);
        if (Marks.Any) Marks.Write(destination[MarkOffset..], Marks.Clusters(_view));
    }

    /// <summary>What one dispatch of LocalLightClusters.cs.hlsl needs to sort the lights, or the marks.</summary>
    internal void WriteDispatch(Span<float> destination, bool marks)
    {
        WriteHeader(destination);
        Span<uint> list = MemoryMarshal.Cast<float, uint>(destination)[(HeaderBytes / 4)..];
        if (!marks)
        {
            (list[0], list[1], list[2], list[3]) = (0, 32, UploadBytes, (uint)Count);
            return;
        }
        PictureClusters clusters = Marks.Clusters(_view);
        (destination[16], destination[17]) = (clusters.Scale, 1 / clusters.Nearest);
        (list[0], list[1], list[2], list[3]) = (MarkOffset + GraphicsSurfaceMarks.ByteCount - GraphicsSurfaceMarks.MaximumMarks * GraphicsSurfaceMark.SizeInBytes,
            GraphicsSurfaceMark.SizeInBytes, UploadBytes + ClusterBytes, (uint)Marks.Count);
    }

    /// <summary>The same as LocalLightClusters.cs.hlsl, for frames that cannot compute, and for tests.</summary>
    internal void WriteClusters(Span<uint> clusters) => Clusters.Write(clusters);

    internal void WriteMarkClusters(Span<uint> clusters) => Marks.Clusters(_view).Write(clusters);

    /// <summary>The cluster in which a shader looks for the lights of a place, or -1.</summary>
    internal int ClusterAt(Vector3 position) => Clusters.At(position);

    internal int MarkClusterAt(Vector3 position) => Marks.Clusters(_view).At(position);
}

public readonly record struct GraphicsLocalLightDiagnostics(int Capacity, int SubmittedLights, int SubmittedShadows = 0, int SubmittedMarks = 0);
