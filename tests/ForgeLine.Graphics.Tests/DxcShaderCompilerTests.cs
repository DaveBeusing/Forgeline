using System.Runtime.InteropServices;
using ForgeLine.Graphics;
using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class DxcShaderCompilerTests
{
    [Fact]
    public void EveryArgumentReachesTheCompilerWithItsEnd()
    {
        string[] arguments = [.. Enumerable.Range(1, 9).Select(static length => new string('a', length))], terminated = DxcShaderCompiler.Terminated(arguments);
        var noise = new List<char[]>();
        for (int round = 0; round < 20_000; round++)
        {
            // Leaves other text in the memory that the next arguments get.
            noise.Add(new string('.', 1 + round % 11).ToCharArray());
            if (noise.Count == 500) noise.Clear();
            var copied = new Vortice.Dxc.Utf16PinnedStringArray(terminated);
            for (int i = 0; i < arguments.Length; i++)
                Assert.Equal(arguments[i], Marshal.PtrToStringUni(Marshal.ReadIntPtr(copied.Handle, i * IntPtr.Size)));
            copied.Release();
        }
    }

    [Fact]
    public void CompileProducesVertexShaderBytecode()
    {
        const string source = """
            float4 VSMain(uint vertexId : SV_VertexID) : SV_Position
            {
                return float4((float)vertexId, 0.0f, 0.0f, 1.0f);
            }
            """;

        var compiler = new DxcShaderCompiler();

        GraphicsShaderBytecode bytecode = compiler.Compile(
            source,
            GraphicsShaderStage.Vertex,
            "VSMain",
            "ShaderCompilerTest.hlsl");

        Assert.Equal(GraphicsShaderStage.Vertex, bytecode.Stage);
        Assert.Equal("VSMain", bytecode.EntryPoint);
        Assert.Equal("ShaderCompilerTest.hlsl", bytecode.SourceName);
        Assert.NotEmpty(bytecode.Data.ToArray());
    }

    [Fact]
    public void CompileRejectsInvalidShaderSource()
    {
        const string source = "this is not valid HLSL";
        var compiler = new DxcShaderCompiler();

        GraphicsShaderCompilationException exception = Assert.Throws<GraphicsShaderCompilationException>(
            () => compiler.Compile(
                source,
                GraphicsShaderStage.Pixel,
                "PSMain",
                "InvalidShader.hlsl"));

        Assert.NotEmpty(exception.Message);
    }
}
