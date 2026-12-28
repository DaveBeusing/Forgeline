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

    public void Validate()
    {
        if (Capacity is < 0 or > MaximumLights) throw new ArgumentOutOfRangeException(nameof(Capacity));
        if (Shadows is < 0 or > MaximumShadows) throw new ArgumentOutOfRangeException(nameof(Shadows));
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
    /// <summary>What the processor writes in every frame.</summary>
    internal const int UploadBytes = LightBytes + BlockerBytes;
    internal const int ByteCount = UploadBytes + ClusterCount * WordsPerCluster * 4;
    internal const int HeaderBytes = 80;
    private const float PictureShare = .9375f;

    private readonly GraphicsLocalLight[] _lights = new GraphicsLocalLight[GraphicsLocalLightSettings.MaximumLights];
    private readonly int[] _blockerCounts = new int[GraphicsLocalLightSettings.MaximumShadows];
    private readonly GraphicsLightBlocker[] _blockers = new GraphicsLightBlocker[GraphicsLocalLightSettings.MaximumShadows * BlockersPerLight];
    private Matrix4x4 _view = Matrix4x4.Identity;

    public int Count { get; private set; }
    public int ShadowCount { get; private set; }
    public ReadOnlySpan<GraphicsLocalLight> Lights => _lights.AsSpan(0, Count);

    /// <param name="viewProjection">World to picture. The last component has to be the distance along the view.</param>
    public void Begin(in Matrix4x4 viewProjection)
    {
        Matrix4x4 view = viewProjection;
        foreach (float value in MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(ref view, 1)))
            if (!float.IsFinite(value)) throw new ArgumentException("The view of the lights must be finite.", nameof(viewProjection));
        Count = ShadowCount = 0;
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

    /// <summary>The slices divide the part of the view that holds lights.</summary>
    private (float Scale, float Nearest) Distances()
    {
        float low = float.MaxValue, high = 0;
        foreach (ref readonly GraphicsLocalLight light in Lights)
        {
            float distance = Row(light.Position, 4), reach = Reach(light);
            low = MathF.Min(low, distance - reach);
            high = MathF.Max(high, distance + reach);
        }
        low = MathF.Max(low, .5f);
        high = MathF.Max(high, low * 1.01f);
        return (Slices / MathF.Log2(high / low) * .9999f, low);
    }

    private static float Reach(in GraphicsLocalLight light) => light.Radius * 1.002f + .01f;

    private float Row(Vector3 at, int column) => column switch
    {
        1 => at.X * _view.M11 + at.Y * _view.M21 + at.Z * _view.M31 + _view.M41,
        2 => at.X * _view.M12 + at.Y * _view.M22 + at.Z * _view.M32 + _view.M42,
        _ => at.X * _view.M14 + at.Y * _view.M24 + at.Z * _view.M34 + _view.M44
    };

    internal void WriteHeader(Span<float> destination)
    {
        (float scale, float nearest) = Count == 0 ? (0, 1) : Distances();
        MemoryMarshal.Cast<float, Matrix4x4>(destination[..16])[0] = _view;
        (destination[16], destination[17], destination[18], destination[19]) = (scale, 1 / nearest, Count, 0);
    }

    internal void WriteLists(Span<byte> destination)
    {
        MemoryMarshal.AsBytes<GraphicsLocalLight>(Lights).CopyTo(destination);
        Span<byte> blockers = destination[LightBytes..];
        MemoryMarshal.AsBytes<int>(_blockerCounts.AsSpan(0, ShadowCount)).CopyTo(blockers);
        MemoryMarshal.AsBytes<GraphicsLightBlocker>(_blockers.AsSpan(0, ShadowCount * BlockersPerLight)).CopyTo(blockers[(4 * GraphicsLocalLightSettings.MaximumShadows)..]);
    }

    /// <summary>The same as LocalLightClusters.cs.hlsl, for frames that cannot compute, and for tests.</summary>
    internal void WriteClusters(Span<uint> clusters)
    {
        clusters[..(ClusterCount * WordsPerCluster)].Clear();
        if (Count == 0) return;
        (float scale, float nearest) = Distances();
        var stretch = new Vector2(new Vector3(_view.M11, _view.M21, _view.M31).Length(), new Vector3(_view.M12, _view.M22, _view.M32).Length());
        for (int number = 0; number < Count; number++)
        {
            Vector3 position = _lights[number].Position;
            float radius = Reach(_lights[number]), distance = Row(position, 4);
            float low = MathF.Max(distance - radius, nearest), high = distance + radius;
            if (high < low) continue;
            var center = new Vector2(Row(position, 1), Row(position, 2));
            int last = Slice(high);
            for (int slice = Slice(low); slice <= last; slice++)
            {
                float near = Math.Clamp(nearest * MathF.Pow(2, slice / scale), low, high), far = Math.Clamp(nearest * MathF.Pow(2, (slice + 1) / scale), low, high);
                float away = distance - Math.Clamp(distance, near, far);
                Vector2 reach = MathF.Sqrt(MathF.Max(radius * radius - away * away, 0)) * stretch, left = center - reach, right = center + reach;
                int left2 = TileX(left.X / (left.X < 0 ? near : far)), right2 = TileX(right.X / (right.X < 0 ? far : near));
                int top = TileY(right.Y / (right.Y < 0 ? far : near)), bottom = TileY(left.Y / (left.Y < 0 ? near : far));
                for (int y = top; y <= bottom; y++)
                for (int x = left2; x <= right2; x++)
                {
                    Span<uint> cluster = clusters.Slice(((slice * TilesY + y) * TilesX + x) * WordsPerCluster, WordsPerCluster);
                    cluster[0] |= 1u << (number / 32);
                    cluster[1 + number / 32] |= 1u << (number % 32);
                }
            }
        }

        int Slice(float at) => (int)Math.Clamp(MathF.Floor(MathF.Log2(at / nearest) * scale), 0, Slices - 1);
        static int TileX(float at) => (int)Math.Clamp(MathF.Floor((at * PictureShare * .5f + .5f) * TilesX), 0, TilesX - 1);
        static int TileY(float at) => (int)Math.Clamp(MathF.Floor((.5f - at * PictureShare * .5f) * TilesY), 0, TilesY - 1);
    }

    /// <summary>The cluster in which a shader looks for the lights of a place, or -1.</summary>
    internal int ClusterAt(Vector3 position)
    {
        if (Count == 0) return -1;
        (float scale, float nearest) = Distances();
        float distance = Row(position, 4), slice = MathF.Log2(MathF.Max(distance / nearest, 1e-6f)) * scale;
        if (slice is < 0 or >= Slices) return -1;
        int x = (int)Math.Clamp((Row(position, 1) / distance * PictureShare * .5f + .5f) * TilesX, 0, TilesX - 1);
        int y = (int)Math.Clamp((.5f - Row(position, 2) / distance * PictureShare * .5f) * TilesY, 0, TilesY - 1);
        return ((int)slice * TilesY + y) * TilesX + x;
    }
}

public readonly record struct GraphicsLocalLightDiagnostics(int Capacity, int SubmittedLights, int SubmittedShadows = 0);
