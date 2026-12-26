using System.Buffers.Binary;
using System.Security.Cryptography;

namespace ForgeLine.Graphics;

/// <summary>Compiled shaders of one build. Each is found by the hash of its source text and compiler arguments.</summary>
internal sealed class GraphicsShaderPackage
{
    private const int KeyBytes = SHA256.HashSizeInBytes;
    private const int HeaderBytes = 12;
    private static ReadOnlySpan<byte> Magic => "FLSHADER"u8;

    private readonly Dictionary<string, byte[]> _shaders;

    private GraphicsShaderPackage(Dictionary<string, byte[]> shaders, string contentHash)
    {
        _shaders = shaders;
        ContentHash = contentHash;
    }

    internal string ContentHash { get; }
    internal int Count => _shaders.Count;

    internal bool TryFind(string key, out byte[]? bytecode) => _shaders.TryGetValue(key, out bytecode);

    /// <summary>Writes the same bytes for the same shaders, in any order.</summary>
    internal static byte[] Write(IEnumerable<KeyValuePair<string, byte[]>> shaders)
    {
        KeyValuePair<string, byte[]>[] sorted = [.. shaders.OrderBy(static shader => shader.Key, StringComparer.Ordinal)];
        using var stream = new MemoryStream();
        Span<byte> number = stackalloc byte[4];
        stream.Write(Magic);
        WriteNumber(stream, number, sorted.Length);
        foreach (var (key, bytecode) in sorted)
        {
            stream.Write(Convert.FromHexString(key));
            WriteNumber(stream, number, bytecode.Length);
            stream.Write(bytecode);
        }
        stream.Write(SHA256.HashData(stream.GetBuffer().AsSpan(0, checked((int)stream.Length))));
        return stream.ToArray();
    }

    internal static GraphicsShaderPackage Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderBytes + KeyBytes || !data.StartsWith(Magic)) throw new InvalidDataException("This is not a shader package.");
        ReadOnlySpan<byte> hash = data[^KeyBytes..], content = data[..^KeyBytes];
        if (!SHA256.HashData(content).AsSpan().SequenceEqual(hash)) throw new InvalidDataException("The shader package is damaged.");
        int count = BinaryPrimitives.ReadInt32LittleEndian(content[Magic.Length..]);
        content = content[HeaderBytes..];
        var shaders = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (int index = 0; index < count; index++)
        {
            string key = Convert.ToHexString(content[..KeyBytes]);
            int length = BinaryPrimitives.ReadInt32LittleEndian(content[KeyBytes..]);
            content = content[(KeyBytes + 4)..];
            shaders.Add(key, content[..length].ToArray());
            content = content[length..];
        }
        if (!content.IsEmpty) throw new InvalidDataException("The shader package has unexpected content.");
        return new(shaders, Convert.ToHexString(hash));
    }

    private static void WriteNumber(MemoryStream stream, Span<byte> buffer, int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        stream.Write(buffer);
    }
}
