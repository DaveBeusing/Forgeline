namespace ForgeLine.Graphics;

public enum GraphicsTextureFormat
{
    Rgba8Unorm = 1,
    Bc7Unorm = 2,
    R8Unorm = 3,
    /// <summary>Two channels that do not depend on each other, one byte for each pixel.</summary>
    Bc5Unorm = 4,
}

internal static class GraphicsTextureFormats
{
    /// <summary>Four by four pixels share 16 bytes.</summary>
    internal static bool InBlocks(GraphicsTextureFormat format) => format is GraphicsTextureFormat.Bc7Unorm or GraphicsTextureFormat.Bc5Unorm;
    internal static int Rows(GraphicsTextureFormat format, int height) => InBlocks(format) ? checked((height + 3) / 4) : height;
    internal static int RowBytes(GraphicsTextureFormat format, int width) => InBlocks(format)
        ? checked((width + 3) / 4 * 16) : checked(width * (format == GraphicsTextureFormat.R8Unorm ? 1 : 4));
}

public enum GraphicsTextureColorSpace
{
    Linear = 1,
    Srgb = 2,
}

public readonly record struct GraphicsTextureMipData(
    int Width,
    int Height,
    int RowPitch,
    byte[] Pixels);

public sealed record GraphicsTextureDescription(
    int Width,
    int Height,
    GraphicsTextureFormat Format,
    GraphicsTextureColorSpace ColorSpace,
    int MipCount)
{
    /// <summary>Return after queuing the copy; staging storage retires at its direct-queue fence.</summary>
    public bool DeferUploadWait { get; init; }
    internal void Validate()
    {
        if (Width <= 0 || Height <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(Width),
                "Texture dimensions must be positive.");
        }

        if (!Enum.IsDefined(Format))
        {
            throw new ArgumentOutOfRangeException(nameof(Format));
        }

        if (!Enum.IsDefined(ColorSpace))
        {
            throw new ArgumentOutOfRangeException(nameof(ColorSpace));
        }

        if (Format is GraphicsTextureFormat.R8Unorm or GraphicsTextureFormat.Bc5Unorm && ColorSpace != GraphicsTextureColorSpace.Linear)
            throw new ArgumentException("Coverage textures require linear data.");

        if (GraphicsTextureFormats.InBlocks(Format) && (Width % 4 != 0 || Height % 4 != 0))
        {
            throw new ArgumentException("Block-compressed top-level dimensions must be multiples of four.");
        }

        if (MipCount <= 0 || MipCount > 32)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MipCount),
                "Texture mip count must be between one and 32.");
        }
    }
}

public sealed class GraphicsTextureData
{
    private readonly GraphicsTextureMipData[] _mips;

    public GraphicsTextureData(
        GraphicsTextureDescription description,
        IEnumerable<GraphicsTextureMipData> mips)
    {
        Description = description ??
            throw new ArgumentNullException(nameof(description));
        ArgumentNullException.ThrowIfNull(mips);

        _mips = mips.ToArray();
        Validate();
    }

    public GraphicsTextureDescription Description { get; }

    public IReadOnlyList<GraphicsTextureMipData> Mips => _mips;

    public long ResidentByteCount =>
        _mips.Sum(
            mip =>
                checked((long)mip.RowPitch * GetRowCount(mip.Height)));

    private int GetRowCount(int height) => GraphicsTextureFormats.Rows(Description.Format, height);

    private void Validate()
    {
        Description.Validate();

        if (_mips.Length != Description.MipCount)
        {
            throw new ArgumentException(
                $"Texture declares {Description.MipCount} mips but provides {_mips.Length}.",
                nameof(_mips));
        }

        if (Description.Format is not (GraphicsTextureFormat.Rgba8Unorm or GraphicsTextureFormat.Bc7Unorm or GraphicsTextureFormat.R8Unorm or GraphicsTextureFormat.Bc5Unorm))
        {
            throw new NotSupportedException(
                $"Texture format {Description.Format} is not supported.");
        }

        int expectedWidth = Description.Width;
        int expectedHeight = Description.Height;

        for (int index = 0; index < _mips.Length; index++)
        {
            GraphicsTextureMipData mip = _mips[index];

            if (mip.Width != expectedWidth || mip.Height != expectedHeight)
            {
                throw new ArgumentException(
                    $"Texture mip {index} is {mip.Width}x{mip.Height}; expected {expectedWidth}x{expectedHeight}.",
                    nameof(_mips));
            }

            int minimumRowPitch = GraphicsTextureFormats.RowBytes(Description.Format, mip.Width);
            if (mip.RowPitch < minimumRowPitch)
            {
                throw new ArgumentException(
                    $"Texture mip {index} row pitch is smaller than its format row width.",
                    nameof(_mips));
            }

            int expectedBytes = checked(mip.RowPitch * GetRowCount(mip.Height));
            if (mip.Pixels is null || mip.Pixels.Length != expectedBytes)
            {
                throw new ArgumentException(
                    $"Texture mip {index} pixel data length does not match its row pitch and height.",
                    nameof(_mips));
            }

            expectedWidth = Math.Max(1, expectedWidth / 2);
            expectedHeight = Math.Max(1, expectedHeight / 2);
        }
    }
}

public interface IGraphicsTexture : IDisposable
{
    GraphicsTextureDescription Description { get; }

    /// <summary>Number under which shaders find this texture in the shared table.</summary>
    int TableIndex => 0;
}
