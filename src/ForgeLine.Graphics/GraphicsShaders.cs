using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace ForgeLine.Graphics;

/// <summary>
/// Shaders of the game. They come from the package next to the program. Shaders that it lacks are compiled once and kept:
/// all of them in a debug build, otherwise only those with freely chosen values such as a cloud cover.
/// </summary>
public sealed class GraphicsShaders : IShaderCompiler
{
    /// <summary>Path of the package, relative to the program.</summary>
    public const string PackagePath = "shaders/forgeline.shaders";

    private static readonly Lazy<GraphicsShaders> s_default = new(() =>
        new(ReadPackage(Path.Combine(AppContext.BaseDirectory, PackagePath)), new DxcShaderCompiler()));

    private readonly GraphicsShaderPackage? _package;
    private readonly IShaderCompiler _compiler;
    private readonly ConcurrentDictionary<string, Lazy<GraphicsShaderBytecode>> _compiled = new(StringComparer.Ordinal);

    internal GraphicsShaders(GraphicsShaderPackage? package, IShaderCompiler compiler)
    {
        _package = package;
        _compiler = compiler;
    }

    public static GraphicsShaders Default => s_default.Value;

    /// <summary>Changes with every shader of the package. Null without a package.</summary>
    internal string? PackageHash => _package?.ContentHash;

    /// <summary>False in debug builds, which compile from source.</summary>
    public bool Packaged => _package is not null;

    /// <summary>Shaders that were compiled because the package lacks them.</summary>
    public int CompiledCount => _compiled.Count;

    public GraphicsShaderBytecode Compile(string source, GraphicsShaderStage stage, string entryPoint, string sourceName = "<memory>")
    {
        string key = Key(source, stage, entryPoint);
        if (_package is not null && _package.TryFind(key, out byte[]? bytecode)) return new(stage, entryPoint, sourceName, bytecode!);
        GraphicsShaderBytecode compiled = _compiled.GetOrAdd(key, _ => new(() =>
        {
            if (_package is not null) Console.WriteLine($"[graphics:shader-compiled] {sourceName} is not in the shader package.");
            return _compiler.Compile(source, stage, entryPoint, sourceName);
        })).Value;
        // Two places can use the same text. Each gets its own name.
        return compiled.Named(sourceName);
    }

    public GraphicsShaderBytecode CompileFile(string path, GraphicsShaderStage stage, string entryPoint) =>
        Compile(File.ReadAllText(path), stage, entryPoint, Path.GetFullPath(path));

    /// <summary>Writes every shader compiled so far.</summary>
    public byte[] WritePackage() => GraphicsShaderPackage.Write(
        _compiled.Select(static shader => KeyValuePair.Create(shader.Key, shader.Value.Value.Data.ToArray())));

    internal static string Key(string source, GraphicsShaderStage stage, string entryPoint) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes($"{string.Join(' ', DxcShaderCompiler.Arguments(stage, entryPoint))}\n{source}")));

    /// <summary>Without a readable package the game still works, it only starts more slowly.</summary>
    internal static GraphicsShaderPackage? ReadPackage(string path)
    {
        try
        {
            return File.Exists(path) ? GraphicsShaderPackage.Read(File.ReadAllBytes(path)) : null;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine($"[graphics:shader-package-unreadable] {exception.Message}");
            return null;
        }
    }
}
