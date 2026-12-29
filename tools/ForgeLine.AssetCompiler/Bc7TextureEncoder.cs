using System.Buffers.Binary;
using BCnEncoder.Encoder;
using ForgeLine.Assets;

namespace ForgeLine.AssetCompiler;

internal static class Bc7TextureEncoder
{
    // Process one texture at a time; reserve CPU capacity for the startup window.
    internal static int WorkerCount => Math.Clamp(Environment.ProcessorCount - 2, 1, 4);
    private const int BandRows = 128;
    private static readonly SemaphoreSlim TextureSlot = new(1, 1);

    internal static IDisposable AcquireTextureSlot(AssetCompilationReporter reporter,
        string? assetId, string path)
    {
        bool acquired = false;
        try
        {
            reporter.Measure("texture-queue", () => { TextureSlot.Wait(); acquired = true; return true; }, assetId, path);
            return new TexturePermit();
        }
        catch
        {
            if (acquired) TextureSlot.Release();
            throw;
        }
    }

    private sealed class TexturePermit : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) TextureSlot.Release();
        }
    }

    internal static byte[] Encode(BcEncoder encoder, RuntimeTextureMipLevel mip,
        AssetCompilationReporter reporter, string? assetId, string path, int level)
    {
        int rowPitch = checked(((mip.Width + 3) / 4) * 16);
        byte[] output = new byte[checked(rowPitch * ((mip.Height + 3) / 4))];
        for (int row = 0; row < mip.Height; row += BandRows)
        {
            int offset = row;
            int rows = Math.Min(BandRows, mip.Height - row);
            byte[] band = reporter.Measure("texture-bc7-band", () =>
                EncodeBand(encoder, mip.Pixels.AsSpan(checked(offset * mip.Width * 4),
                    checked(rows * mip.Width * 4)), mip.Width, rows),
                assetId, path, $"mip={level} row={row} rows={rows} height={mip.Height} workers={WorkerCount}");
            band.CopyTo(output, checked(row / 4 * rowPitch));
        }
        return output;
    }

    /// <summary>
    /// Sheets and atlases are empty in many places. Every block of 4 x 4 pixels is encoded for itself, so a block that comes
    /// again only has to be copied.
    /// </summary>
    internal static byte[] EncodeBand(BcEncoder encoder, ReadOnlySpan<byte> pixels, int width, int rows)
    {
        const int side = 4, pixelBytes = side * side * 4, blockBytes = 16;
        int across = width / side, count = across * (rows / side);
        if (width % side != 0 || rows % side != 0) return Whole(pixels, rows);
        var numbers = new int[count];
        var known = new Dictionary<Block, int>(count);
        Span<byte> block = stackalloc byte[pixelBytes];
        for (int i = 0; i < count; i++)
        {
            for (int y = 0; y < side; y++) pixels.Slice(((i / across * side + y) * width + i % across * side) * 4, side * 4).CopyTo(block[(y * side * 4)..]);
            var key = new Block(Part(block, 0), Part(block, 1), Part(block, 2), Part(block, 3));
            if (!known.TryGetValue(key, out numbers[i])) known.Add(key, numbers[i] = known.Count);
        }
        if (known.Count > count * 7 / 8) return Whole(pixels, rows);
        int height = (known.Count + across - 1) / across * side;
        var different = new byte[width * height * 4];
        var placed = new bool[known.Count];
        for (int i = 0; i < count; i++)
        {
            int number = numbers[i];
            if (placed[number]) continue;
            placed[number] = true;
            for (int y = 0; y < side; y++)
                pixels.Slice(((i / across * side + y) * width + i % across * side) * 4, side * 4).CopyTo(different.AsSpan(((number / across * side + y) * width + number % across * side) * 4));
        }
        byte[] encoded = Whole(different, height), output = new byte[count * blockBytes];
        for (int i = 0; i < count; i++) encoded.AsSpan(numbers[i] * blockBytes, blockBytes).CopyTo(output.AsSpan(i * blockBytes));
        return output;

        byte[] Whole(ReadOnlySpan<byte> image, int lines) => encoder.EncodeToRawBytes(image, width, lines, PixelFormat.Rgba32)[0];
        static UInt128 Part(ReadOnlySpan<byte> bytes, int part) => BinaryPrimitives.ReadUInt128LittleEndian(bytes[(part * 16)..]);
    }

    private readonly record struct Block(UInt128 First, UInt128 Second, UInt128 Third, UInt128 Fourth);
}
