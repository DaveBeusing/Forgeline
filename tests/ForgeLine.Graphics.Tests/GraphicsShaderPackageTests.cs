using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class GraphicsShaderPackageTests
{
    private static readonly string FirstKey = GraphicsShaders.Key("first", GraphicsShaderStage.Vertex, "VSMain");
    private static readonly string SecondKey = GraphicsShaders.Key("second", GraphicsShaderStage.Pixel, "PSMain");

    [Fact]
    public void APackageReturnsItsShadersAndDoesNotDependOnTheirOrder()
    {
        byte[] data = GraphicsShaderPackage.Write([new(FirstKey, [1, 2, 3]), new(SecondKey, [])]);
        Assert.Equal(data, GraphicsShaderPackage.Write([new(SecondKey, []), new(FirstKey, [1, 2, 3])]));

        GraphicsShaderPackage package = GraphicsShaderPackage.Read(data);
        Assert.Equal(2, package.Count);
        Assert.True(package.TryFind(FirstKey, out byte[]? first));
        Assert.Equal([1, 2, 3], first);
        Assert.False(package.TryFind(GraphicsShaders.Key("first", GraphicsShaderStage.Pixel, "VSMain"), out _));
        Assert.NotEqual(package.ContentHash, GraphicsShaderPackage.Read(GraphicsShaderPackage.Write([new(FirstKey, [1, 2, 3])])).ContentHash);
    }

    [Fact]
    public void ADamagedOrMissingPackageIsNotUsed()
    {
        byte[] data = GraphicsShaderPackage.Write([new(FirstKey, [1, 2, 3])]);
        string path = Path.Combine(Path.GetTempPath(), $"forgeline-shaders-{Guid.NewGuid():N}");
        Assert.Null(GraphicsShaders.ReadPackage(path));
        try
        {
            File.WriteAllBytes(path, data);
            Assert.NotNull(GraphicsShaders.ReadPackage(path));
            for (int index = 0; index < data.Length; index++)
            {
                byte[] damaged = [.. data];
                damaged[index] ^= 0x10;
                Assert.Throws<InvalidDataException>(() => GraphicsShaderPackage.Read(damaged));
            }
            File.WriteAllBytes(path, data[..^5]);
            Assert.Null(GraphicsShaders.ReadPackage(path));
            File.WriteAllBytes(path, []);
            Assert.Null(GraphicsShaders.ReadPackage(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void PackagedShadersNeedNoCompilerAndOthersAreCompiledOnce()
    {
        var compiler = new CountingCompiler();
        var shaders = new GraphicsShaders(GraphicsShaderPackage.Read(GraphicsShaderPackage.Write([new(FirstKey, [7])])), compiler);

        GraphicsShaderBytecode packaged = shaders.Compile("first", GraphicsShaderStage.Vertex, "VSMain", "First.hlsl");
        Assert.Equal([7], packaged.Data.ToArray());
        Assert.Equal((GraphicsShaderStage.Vertex, "VSMain", "First.hlsl"), (packaged.Stage, packaged.EntryPoint, packaged.SourceName));
        Assert.Equal((0, 0), (compiler.Count, shaders.CompiledCount));

        Parallel.For(0, 16, _ => shaders.Compile("second", GraphicsShaderStage.Pixel, "PSMain"));
        Assert.Equal((1, 1), (compiler.Count, shaders.CompiledCount));
        Assert.Equal("Second.hlsl", shaders.Compile("second", GraphicsShaderStage.Pixel, "PSMain", "Second.hlsl").SourceName);
        Assert.Equal(1, compiler.Count);
        Assert.True(GraphicsShaderPackage.Read(shaders.WritePackage()).TryFind(SecondKey, out _));
    }

    [Fact]
    public void IncludedFilesReplaceTheirIncludeLine()
    {
        string pixel = GraphicsShaderText.Read(typeof(GraphicsShaders).Assembly, "SceneComposite.ps.hlsl");
        Assert.StartsWith("struct Output {", pixel);
        Assert.DoesNotContain("#include", pixel);
        Assert.DoesNotContain('\r', pixel);
        Assert.Throws<FileNotFoundException>(() => GraphicsShaderText.Read(typeof(GraphicsShaders).Assembly, "Missing.hlsl"));
    }

    private sealed class CountingCompiler : IShaderCompiler
    {
        private int _count;
        internal int Count => _count;

        public GraphicsShaderBytecode Compile(string source, GraphicsShaderStage stage, string entryPoint, string sourceName = "<memory>")
        {
            Interlocked.Increment(ref _count);
            return new(stage, entryPoint, sourceName, [1]);
        }

        public GraphicsShaderBytecode CompileFile(string path, GraphicsShaderStage stage, string entryPoint) => throw new NotSupportedException();
    }
}
