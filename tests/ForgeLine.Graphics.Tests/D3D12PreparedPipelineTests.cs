using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class D3D12PreparedPipelineTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"forgeline-pipelines-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void PreparedPipelinesAreTakenInsteadOfCreatedAndCanBeUsedByTwoRenderers()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Prepared Pipeline Test", 320, 240));
        using var graphics = Create(window, null);
        GraphicsPipelineDescription[] descriptions = Descriptions();
        graphics.PreparePipelines(descriptions);
        graphics.PreparePipelines(descriptions);

        long before = graphics.WorkTotals.PipelinesCreated;
        using IGraphicsPipeline first = graphics.CreateGraphicsPipeline(descriptions[0]);
        using IGraphicsPipeline second = graphics.CreateGraphicsPipeline(descriptions[0] with { });
        Assert.Equal(before, graphics.WorkTotals.PipelinesCreated);
        Draw(graphics, first);
        first.Dispose();
        graphics.WaitForIdle();
        Draw(graphics, second);

        using IGraphicsPipeline unprepared = graphics.CreateGraphicsPipeline(descriptions[0] with { DepthEnabled = true });
        Assert.Equal(before + 1, graphics.WorkTotals.PipelinesCreated);
        Draw(graphics, unprepared);
    }

    [Fact]
    public void ADeviceCanCloseWhilePipelinesAreStillPrepared()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Pipeline Shutdown Test", 320, 240));
        using var graphics = Create(window, _directory);
        graphics.PreparePipelines(Descriptions());
    }

    [Fact]
    public void AnEmptyDriverCacheIsNoWarning()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Empty Pipeline Cache Test", 320, 240));
        using IGraphicsDevice graphics = GraphicsDeviceFactory.CreateForWindow(window, new GraphicsConfiguration
        { EnableDebugLayer = true, EnableVSync = false, ForceSoftwareAdapter = true, PipelineCacheDirectory = _directory });
        foreach (GraphicsPipelineDescription description in Descriptions())
        {
            using IGraphicsPipeline pipeline = graphics.CreateGraphicsPipeline(description);
        }
        Assert.Equal(0, graphics.Diagnostics.Debug.WarningCount);
        Assert.Equal(0, graphics.Diagnostics.Debug.ErrorCount);
    }

    [Fact]
    public void TheSecondStartTakesStoredPipelinesAndReplacesADamagedFile()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Pipeline Cache Test", 320, 240));
        GraphicsPipelineDescription[] descriptions = Descriptions();
        Assert.Equal(0, Start());
        // A driver without pipeline libraries stores nothing.
        if (!Directory.Exists(_directory)) return;
        string file = Assert.Single(Directory.GetFiles(_directory));
        Assert.Equal(descriptions.Length, Start());

        byte[] damaged = File.ReadAllBytes(file);
        damaged[^1] ^= 1;
        File.WriteAllBytes(file, damaged);
        Assert.Equal(0, Start());
        Assert.Equal(descriptions.Length, Start());
        Assert.Equal(file, Assert.Single(Directory.GetFiles(_directory)));

        int Start()
        {
            using var graphics = Create(window, _directory);
            foreach (GraphicsPipelineDescription description in descriptions)
            {
                using IGraphicsPipeline pipeline = graphics.CreateGraphicsPipeline(description);
                Draw(graphics, pipeline);
            }
            return graphics.StoredPipelinesUsed;
        }
    }

    [Fact]
    public void AnotherDriverOrShaderPackageStartsANewFileAndOldFilesGo()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Pipeline Identity Test", 320, 240));
        using var graphics = Create(window, null);
        var device = Assert.IsType<Vortice.Direct3D12.ID3D12Device>(typeof(D3D12GraphicsDevice)
            .GetField("_device", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(graphics));
        GraphicsPipelineDescription description = Descriptions()[0];
        for (int driver = 0; driver < 6; driver++)
        {
            using D3D12PipelineCache? cache = D3D12PipelineCache.Open(device, _directory, $"driver {driver}");
            if (cache is null) return;
            using IGraphicsPipeline pipeline = graphics.CreateWithCache(description, cache);
            Assert.Equal(0, cache.LoadedCount);
            cache.Save();
        }
        Assert.Equal(4, Directory.GetFiles(_directory).Length);
    }

    [Fact]
    public void EveryPropertyOfAPipelineChangesItsKey()
    {
        GraphicsPipelineDescription basis = Descriptions()[0];
        GraphicsPipelineDescription[] changed =
        [
            basis, basis with { VertexShader = basis.PixelShader }, basis with { PixelShader = basis.VertexShader },
            basis with { VertexElements = [new("POSITION", 0, GraphicsVertexElementFormat.Float2, 0)] },
            basis with { VertexElements = [new("POSITION", 0, GraphicsVertexElementFormat.Float2, 4)] },
            basis with { VertexRootConstantCount = 4 }, basis with { PixelTextureCount = 1 },
            basis with { PrimitiveTopology = GraphicsPrimitiveTopology.LineList }, basis with { CullMode = GraphicsCullMode.Clockwise },
            basis with { DepthEnabled = true }, basis with { DepthAlwaysPass = true }, basis with { DepthTest = GraphicsDepthTest.HiddenReadOnly },
            basis with { AlphaBlendEnabled = true }, basis with { SceneDepthReceiver = true }, basis with { SceneColorReceiver = true }, basis with { VertexConstantsInBuffer = true },
            basis with { DirectionalShadowReceiver = true }, basis with { TargetFormat = GraphicsFrameTargetFormat.Rgba16Float },
            basis with { FadesSurfaceAlpha = true }, basis with { MaterialTable = true }, basis with { MaterialTable = true, VertexTextures = true }, basis with { LocalLightReceiver = true },
            basis with { VertexShaderBuffer = true }, basis with { OverlaysLayer = true }
        ];
        Assert.Equal(changed.Length, changed.Select(GraphicsPipelineKey.Create).Distinct().Count());
        // A new property needs a place in the key and in this test.
        Assert.Equal(22, typeof(GraphicsPipelineDescription).GetProperties().Count(static property => property.CanWrite));
        Assert.Equal(GraphicsPipelineKey.Create(basis), GraphicsPipelineKey.Create(basis with { }));
    }

    [Fact]
    public void ComputePipelinesUseTheSameFile()
    {
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new WindowConfiguration("FORGELINE Pipeline Test", 64, 64));
        for (int start = 0; start < 2; start++)
        {
            using D3D12GraphicsDevice graphics = Create(window, _directory);
            using var pyramid = new DepthPyramid(graphics, new DxcShaderCompiler());
            Assert.Equal(start, graphics.StoredPipelinesUsed);
        }
    }

    [Fact]
    public void EveryPropertyOfAComputePipelineChangesItsKey()
    {
        const string source = "[numthreads(COUNT, 1, 1)] void CSMain() { }";
        GraphicsShaderBytecode Shader(string count) =>
            new DxcShaderCompiler().Compile(source.Replace("COUNT", count, StringComparison.Ordinal), GraphicsShaderStage.Compute, "CSMain");
        var basis = new GraphicsComputePipelineDescription(Shader("1"));
        GraphicsComputePipelineDescription[] changed =
        [
            basis, basis with { Shader = Shader("2") }, basis with { ConstantCount = 1 }, basis with { BufferCount = 1 },
            basis with { WritableBufferCount = 1 }, basis with { TextureCount = 1 }, basis with { WritableTextureCount = 1 }
        ];
        Assert.Equal(changed.Length, changed.Select(GraphicsPipelineKey.Create).Distinct().Count());
        // A new property needs a place in the key and in this test.
        Assert.Equal(6, typeof(GraphicsComputePipelineDescription).GetProperties().Count(static property => property.CanWrite));
    }

    [Fact]
    public void RecordingPipelinesAlsoCompilesComputeShaders()
    {
        var shaders = new GraphicsShaders(null, new DxcShaderCompiler());
        var recorder = new GraphicsPipelineRecorder(new(false, 1, true), GraphicsAtmosphereSettings.Default, default, default);
        using var pyramid = new DepthPyramid(recorder, shaders);
        Assert.Single(recorder.ComputeDescriptions);
        Assert.Equal(1, shaders.CompiledCount);
    }

    private static D3D12GraphicsDevice Create(IWindow window, string? cache) => (D3D12GraphicsDevice)GraphicsDeviceFactory.CreateForWindow(window,
        new GraphicsConfiguration { EnableDebugLayer = false, EnableVSync = false, AllowSoftwareAdapterFallback = true, PipelineCacheDirectory = cache });

    private static void Draw(D3D12GraphicsDevice graphics, IGraphicsPipeline pipeline) => graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
    {
        context.SetPipeline(pipeline);
        context.Draw(3);
    });

    private static GraphicsPipelineDescription[] Descriptions()
    {
        const string source = """
            float4 VSMain(uint id : SV_VertexID) : SV_Position { return float4(float2((id << 1) & 2, id & 2) * float2(2, -2) + float2(-1, 1), 0, 1); }
            float4 PSMain() : SV_Target0 { return float4(0.2, 0.4, 0.6, 1); }
            """;
        var compiler = new DxcShaderCompiler();
        var plain = new GraphicsPipelineDescription(compiler.Compile(source, GraphicsShaderStage.Vertex, "VSMain"),
            compiler.Compile(source, GraphicsShaderStage.Pixel, "PSMain")) { CullMode = GraphicsCullMode.None };
        return [plain, plain with { AlphaBlendEnabled = true }];
    }
}
