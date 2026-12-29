namespace ForgeLine.Graphics;

/// <summary>The two steps that light the air: every cell on its own, then the sum along the view.</summary>
public static class AirVolumeShaders
{
    public static void CreateAll(IGraphicsPipelineFactory graphics) { CreateLight(graphics); CreateSum(graphics); }

    internal static IGraphicsComputePipeline CreateLight(IGraphicsPipelineFactory graphics) => graphics.CreateComputePipeline(new(Compile("AirLight.cs.hlsl"))
        { BufferCount = 2, TextureCount = 2, WritableTextureCount = 1 });

    internal static IGraphicsComputePipeline CreateSum(IGraphicsPipelineFactory graphics) => graphics.CreateComputePipeline(new(Compile("AirSum.cs.hlsl"))
        { BufferCount = 1, TextureCount = 1, WritableTextureCount = 1 });

    private static GraphicsShaderBytecode Compile(string file) => GraphicsShaders.Default.Compile(
        GraphicsShaderText.Read(typeof(AirVolumeShaders).Assembly, file), GraphicsShaderStage.Compute, "CSMain", file);
}
