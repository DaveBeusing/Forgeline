namespace ForgeLine.Graphics;

/// <summary>Blends the picture of this frame with the ones before.</summary>
public static class TemporalBlendShader
{
    internal const int ConstantCount = 24;

    public static IGraphicsPipeline CreatePipeline(IGraphicsPipelineFactory graphics)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        bool occlusion = graphics.AmbientOcclusion.Enabled;
        return Create(graphics, "TemporalBlend.ps.hlsl", "TemporalBlendPixel.hlsl", occlusion ? "#define OCCLUSION 1\n" : "#define OCCLUSION 0\n", occlusion ? 5 : 4);
    }

    public static IGraphicsPipeline CreateCopy(IGraphicsPipelineFactory graphics) =>
        Create(graphics, "TemporalCopy.ps.hlsl", "TemporalCopyPixel.hlsl", "", 1);

    private static IGraphicsPipeline Create(IGraphicsPipelineFactory graphics, string pixel, string name, string defines, int textures)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        var assembly = typeof(TemporalBlendShader).Assembly;
        return graphics.CreateGraphicsPipeline(new(
            GraphicsShaders.Default.Compile(GraphicsShaderText.Read(assembly, "TemporalBlend.vs.hlsl"), GraphicsShaderStage.Vertex, "VSMain", "TemporalBlendVertex.hlsl"),
            GraphicsShaders.Default.Compile(defines + GraphicsShaderText.Read(assembly, pixel), GraphicsShaderStage.Pixel, "PSMain", name))
        {
            CullMode = GraphicsCullMode.None, PixelTextureCount = textures, VertexRootConstantCount = ConstantCount,
            TargetFormat = GraphicsFrameTargetFormat.Rgba16Float
        });
    }
}
