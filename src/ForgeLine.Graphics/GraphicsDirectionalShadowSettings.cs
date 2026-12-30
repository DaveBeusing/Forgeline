using System.Numerics;
using System.Runtime.InteropServices;

namespace ForgeLine.Graphics;

public enum DirectionalShadowQuality { Disabled, Low, Medium, High, Ultra }

public readonly record struct GraphicsDirectionalShadowSettings(DirectionalShadowQuality Quality)
{
    public const int ConstantArenaBytesPerFrame = 256 * 4096;
    public bool Enabled => Quality != DirectionalShadowQuality.Disabled;
    /// <summary>Texels along the side of one shadow view.</summary>
    public int Resolution => Quality switch { DirectionalShadowQuality.Low => 1024, DirectionalShadowQuality.Medium or DirectionalShadowQuality.High => 2048, DirectionalShadowQuality.Ultra => 3072, _ => 0 };
    /// <summary>Number of shadow views. They lie next to each other in one map.</summary>
    public int CascadeCount => Quality switch { DirectionalShadowQuality.Low => 1, DirectionalShadowQuality.Medium => 3, DirectionalShadowQuality.High or DirectionalShadowQuality.Ultra => 4, _ => 0 };
    public int MapWidth => Resolution * CascadeCount;
    /// <summary>Half the side of the largest square one view may cover, in meters.</summary>
    public float MaximumRadius => Quality switch { DirectionalShadowQuality.Low => 200, >= DirectionalShadowQuality.Medium => 2400, _ => 0 };
    public float MaximumDepthRange => Enabled ? MaximumRadius * 5 + 1200 : 0;
    /// <summary>The depth comparisons around a point reach this many texels further than the plain four.</summary>
    public int FilterRadius => Quality >= DirectionalShadowQuality.Medium ? 1 : 0;
    /// <summary>Limits for one view.</summary>
    public int MaximumCasters => Quality switch { DirectionalShadowQuality.Low => 1024, DirectionalShadowQuality.Medium => 4096, DirectionalShadowQuality.High or DirectionalShadowQuality.Ultra => 8192, _ => 0 };
    /// <summary>While a part of the shadows is kept for later frames, a view may show this many times as many casters.</summary>
    public const int KeptShare = 4;
    public int MaximumDraws => Enabled ? 256 : 0;
    public long PayloadBytes => (long)MapWidth * Resolution * 4;
    public long ConstantUploadPayloadBytes(int buffers)
    {
        if (buffers is < GraphicsConfiguration.MinimumBufferCount or > GraphicsConfiguration.MaximumBufferCount)
            throw new ArgumentOutOfRangeException(nameof(buffers));
        return Enabled ? (long)ConstantArenaBytesPerFrame * buffers : 0;
    }
    public void Validate()
    {
        if (!Enum.IsDefined(Quality)) throw new ArgumentOutOfRangeException(nameof(Quality));
    }
}

/// <summary>One shadow view: a square seen along the light. Several of them form <see cref="GraphicsShadowCascades"/>.</summary>
public readonly record struct GraphicsDirectionalShadowFrame(Matrix4x4 ViewProjection, Vector3 Center, float Radius, float DepthRange, float ContactStrength = 0.12f, float Strength = 1)
{
    /// <summary>Position in its <see cref="GraphicsShadowCascades"/>, zero for the nearest view.</summary>
    public int Cascade { get; init; }

    public void Validate()
    {
        Matrix4x4 projection = ViewProjection;
        foreach (float component in MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(ref projection, 1)))
            if (!float.IsFinite(component)) throw new ArgumentException("Shadow matrix must be finite.");
        if (!float.IsFinite(Center.X) || !float.IsFinite(Center.Y) || !float.IsFinite(Center.Z) ||
            !float.IsFinite(Radius) || Radius <= 0 || !float.IsFinite(DepthRange) || DepthRange <= 0 ||
            !float.IsFinite(ContactStrength) || ContactStrength is < 0 or > 0.15f ||
            !float.IsFinite(Strength) || Strength is < 0 or > 1 ||
            !Matrix4x4.Invert(ViewProjection, out Matrix4x4 inverse) || !float.IsFinite(inverse.M11))
            throw new ArgumentException("Shadow frame must contain finite, invertible projection and bounded strengths.");
    }
}

public readonly record struct GraphicsDirectionalShadowDiagnostics(DirectionalShadowQuality Quality, int Resolution, int CascadeCount,
    long TexturePayloadBytes, int ShaderResourceDescriptors, int DrawCalls, int SubmittedCasters, double? CpuMilliseconds,
    ulong GpuSubmissionFence, double? GpuMilliseconds)
{
    public ulong CpuSubmission { get; init; }
    public long ConstantUploadBytes { get; init; }
    /// <summary>Depth comparisons per pixel and view. Only the narrow blend between two views needs both.</summary>
    public int MaximumPcfDepthSamples => Quality switch
    {
        DirectionalShadowQuality.Disabled => 0,
        DirectionalShadowQuality.Low => 4,
        _ => 16
    };
}
