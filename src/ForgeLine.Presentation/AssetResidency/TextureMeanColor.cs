using System.Buffers.Binary;
using System.Numerics;
using ForgeLine.Assets;

namespace ForgeLine.Presentation;

/// <summary>Mean color of a texture, read from its smallest mip.</summary>
internal static class TextureMeanColor
{
    // Bits of one BC7 block for each mode: subsets, partition, rotation, index selection, color, alpha, bits shared by an
    // end point, bits shared by a subset, first indices, second indices.
    private static ReadOnlySpan<byte> Modes =>
    [
        3, 4, 0, 0, 4, 0, 1, 0, 3, 0,
        2, 6, 0, 0, 6, 0, 0, 1, 3, 0,
        3, 6, 0, 0, 5, 0, 0, 0, 2, 0,
        2, 6, 0, 0, 7, 0, 1, 0, 2, 0,
        1, 0, 2, 1, 5, 6, 0, 0, 2, 3,
        1, 0, 2, 0, 7, 8, 0, 0, 2, 2,
        1, 0, 0, 0, 7, 7, 1, 0, 4, 0,
        2, 6, 0, 0, 5, 5, 1, 0, 2, 0
    ];

    /// <summary>Linear, from 0 to 1.</summary>
    internal static Vector3 Of(RuntimeTextureData texture)
    {
        RuntimeTextureMipLevel mip = texture.Mips[^1];
        Vector3 sum = Vector3.Zero;
        int count = 0;
        if (texture.Format == RuntimeTextureFormat.Bc7Unorm)
        {
            // A complete chain ends with one pixel, and that is the first one of the only block.
            for (int block = 0; block + 16 <= mip.Pixels.Length; block += 16, count++)
                sum += Linear(FirstPixel(mip.Pixels.AsSpan(block, 16)), texture.ColorSpace);
        }
        else
        {
            for (int y = 0; y < mip.Height; y++)
            for (int x = 0; x < mip.Width; x++, count++)
            {
                ReadOnlySpan<byte> pixel = mip.Pixels.AsSpan(y * mip.RowPitch + x * 4, 3);
                sum += Linear(new(pixel[0], pixel[1], pixel[2]), texture.ColorSpace);
            }
        }
        return sum / count;
    }

    private static Vector3 Linear(Vector3 bytes, RuntimeTextureColorSpace space)
    {
        Vector3 value = bytes / 255;
        return space == RuntimeTextureColorSpace.Srgb ? new(Decode(value.X), Decode(value.Y), Decode(value.Z)) : value;
    }

    private static float Decode(float value) => value <= .04045f ? value / 12.92f : MathF.Pow((value + .055f) / 1.055f, 2.4f);

    /// <summary>
    /// Color of the first pixel of a BC7 block, from 0 to 255. It belongs to the first subset in every partition, so the
    /// tables of the partitions are not needed.
    /// </summary>
    internal static Vector3 FirstPixel(ReadOnlySpan<byte> block)
    {
        UInt128 bits = new(BinaryPrimitives.ReadUInt64LittleEndian(block[8..]), BinaryPrimitives.ReadUInt64LittleEndian(block));
        int mode = 0;
        while (mode < 8 && (bits >> mode & 1) == 0) mode++;
        if (mode == 8) return Vector3.Zero;
        int at = mode + 1;
        ReadOnlySpan<byte> shape = Modes.Slice(mode * 10, 10);
        int subsets = shape[0], color = shape[4], alpha = shape[5], ends = subsets * 2;
        Read(shape[1]);
        int rotation = Read(shape[2]), selection = Read(shape[3]);
        Span<int> end0 = stackalloc int[4], end1 = stackalloc int[4];
        for (int channel = 0; channel < 4; channel++)
        {
            int size = channel < 3 ? color : alpha;
            if (size == 0) { end0[channel] = end1[channel] = 255; continue; }
            end0[channel] = Read(size); end1[channel] = Read(size);
            at += (ends - 2) * size;
        }
        int shared0 = 0, shared1 = 0, more = shape[6] + shape[7];
        if (shape[6] == 1) { shared0 = Read(1); shared1 = Read(1); at += ends - 2; }
        else if (shape[7] == 1) { shared0 = shared1 = Read(1); at += subsets - 1; }
        for (int channel = 0; channel < 4; channel++)
        {
            int size = channel < 3 ? color : alpha;
            if (size == 0) continue;
            end0[channel] = Widen(more == 0 ? end0[channel] : end0[channel] << 1 | shared0, size + more);
            end1[channel] = Widen(more == 0 ? end1[channel] : end1[channel] << 1 | shared1, size + more);
        }
        // The highest bit of the first index is always zero and not stored.
        int first = shape[8], second = shape[9], start = at;
        int colorIndex = Read(first - 1), alphaIndex = colorIndex, colorBits = first, alphaBits = first;
        if (second > 0)
        {
            at = start + first * 16 - 1;
            (alphaIndex, alphaBits) = (Read(second - 1), second);
            if (selection == 1) (colorIndex, colorBits, alphaIndex, alphaBits) = (alphaIndex, alphaBits, colorIndex, colorBits);
        }
        float share = Weight(colorIndex, colorBits);
        Vector3 result = Vector3.Lerp(new(end0[0], end0[1], end0[2]), new(end1[0], end1[1], end1[2]), share);
        float last = float.Lerp(end0[3], end1[3], Weight(alphaIndex, alphaBits));
        return rotation switch { 1 => result with { X = last }, 2 => result with { Y = last }, 3 => result with { Z = last }, _ => result };

        int Read(int size)
        {
            int value = (int)(bits >> at & ((UInt128.One << size) - 1));
            at += size;
            return value;
        }
    }

    private static float Weight(int index, int bits)
    {
        ReadOnlySpan<byte> weights = bits switch
        {
            2 => [0, 21, 43, 64],
            3 => [0, 9, 18, 27, 37, 46, 55, 64],
            _ => [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64]
        };
        return weights[index] / 64f;
    }

    private static int Widen(int value, int size) { value <<= 8 - size; return value | value >> size; }
}
