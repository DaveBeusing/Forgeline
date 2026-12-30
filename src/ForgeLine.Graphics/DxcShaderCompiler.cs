using Vortice.Dxc;

namespace ForgeLine.Graphics;

public sealed class DxcShaderCompiler : IShaderCompiler
{
    private static long s_compiled;
    /// <summary>Shaders compiled by this process so far.</summary>
    internal static long CompiledCount => Interlocked.Read(ref s_compiled);

    /// <summary>Everything besides the source that decides about the result.</summary>
    internal static string[] Arguments(GraphicsShaderStage stage, string entryPoint) =>
    [
        "-E",
        entryPoint,
        "-T",
        stage switch
        {
            GraphicsShaderStage.Vertex => "vs_6_0",
            GraphicsShaderStage.Pixel => "ps_6_0",
            GraphicsShaderStage.Compute => "cs_6_0",
            _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unsupported shader stage.")
        },
        "-HV",
        "2021",
        "-Ges",
        "-WX",
#if DEBUG
        "-Od",
#else
        "-O3",
#endif
    ];

    /// <summary>
    /// The binding copies one character more than an argument has and takes it for the end. That character is whatever
    /// lies behind the text in memory, so now and then the compiler got an argument like "-Ges.". Here it is always the end.
    /// </summary>
    internal static string[] Terminated(string[] arguments) => [.. arguments.Select(static argument => argument + '\0')];

    public GraphicsShaderBytecode Compile(
        string source,
        GraphicsShaderStage stage,
        string entryPoint,
        string sourceName = "<memory>")
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            throw new ArgumentException("Shader source must not be empty.", nameof(source));
        }

        if (string.IsNullOrWhiteSpace(entryPoint))
        {
            throw new ArgumentException("Shader entry point must not be empty.", nameof(entryPoint));
        }

        using IDxcResult result = DxcCompiler.Compile(source, Terminated([sourceName, .. Arguments(stage, entryPoint)]));
        if (result.GetStatus().Failure)
        {
            string errors = result.GetErrors();
            throw new GraphicsShaderCompilationException(
                string.IsNullOrWhiteSpace(errors)
                    ? $"DXC failed to compile {sourceName} ({stage})."
                    : errors.Trim());
        }

        Interlocked.Increment(ref s_compiled);
        return new GraphicsShaderBytecode(
            stage,
            entryPoint,
            sourceName,
            result.GetObjectBytecodeArray());
    }

    public GraphicsShaderBytecode CompileFile(
        string path,
        GraphicsShaderStage stage,
        string entryPoint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string fullPath = Path.GetFullPath(path);
        string source = File.ReadAllText(fullPath);
        return Compile(source, stage, entryPoint, fullPath);
    }
}
