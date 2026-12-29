using System.Numerics;

namespace ForgeLine.Graphics;

public enum GraphicsWritableTextureFormat
{
    R32Float = 1,
    R32Uint = 2,
    Rgba16Float = 3,
    Rgba8Unorm = 4,
    /// <summary>Light without alpha. Passes can write it but not read it back while writing.</summary>
    Rg11B10Float = 5,
    /// <summary>Finer steps than eight bits, but only four values of alpha.</summary>
    Rgb10A2Unorm = 6,
}

public sealed record GraphicsWritableTextureDescription(int Width, int Height, GraphicsWritableTextureFormat Format, int MipCount = 1)
{
    internal const int MaximumDimension = 16384;
    /// <summary>Copies to a buffer place every row at a multiple of this.</summary>
    public const int RowAlignment = 256;

    public int BytesPerPixel => Format == GraphicsWritableTextureFormat.Rgba16Float ? 8 : 4;
    public int MipWidth(int mip) => Math.Max(1, Width >> mip);
    public int MipHeight(int mip) => Math.Max(1, Height >> mip);

    /// <summary>Distance between two rows after <see cref="IGraphicsCommandContext.CopyTexture"/>.</summary>
    public int CopyRowPitch(int mip) => (MipWidth(mip) * BytesPerPixel + RowAlignment - 1) / RowAlignment * RowAlignment;

    /// <summary>Bytes that <see cref="IGraphicsCommandContext.CopyTexture"/> writes for one mip.</summary>
    public int CopyBytes(int mip) => CopyRowPitch(mip) * (MipHeight(mip) - 1) + MipWidth(mip) * BytesPerPixel;

    public static int FullMipCount(int width, int height) => BitOperations.Log2((uint)Math.Max(width, height)) + 1;

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(Width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(Height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Width, MaximumDimension);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Height, MaximumDimension);
        if (!Enum.IsDefined(Format)) throw new ArgumentOutOfRangeException(nameof(Format));
        ArgumentOutOfRangeException.ThrowIfLessThan(MipCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MipCount, FullMipCount(Width, Height));
    }
}

/// <summary>A texture that compute passes write and that later passes read.</summary>
public interface IGraphicsWritableTexture : IDisposable
{
    GraphicsWritableTextureDescription Description { get; }
}
