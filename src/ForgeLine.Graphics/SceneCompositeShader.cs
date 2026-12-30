namespace ForgeLine.Graphics;

/// <summary>Turns the linear scene into display colors.</summary>
public static class SceneCompositeShader
{
    internal const int ConstantCount = 48;
    internal static string Vertex => GraphicsShaderText.Read(typeof(SceneCompositeShader).Assembly, "SceneComposite.vs.hlsl");
    internal static string Pixel => GraphicsShaderText.Read(typeof(SceneCompositeShader).Assembly, "SceneComposite.ps.hlsl");

    public static IGraphicsPipeline CreatePipeline(IGraphicsPipelineFactory graphics)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        return graphics.CreateGraphicsPipeline(Describe(graphics.Atmosphere, graphics.SceneOutput.ResolutionScale < 1 && !graphics.TemporalAntialiasing, graphics.AmbientOcclusion.Enabled && !graphics.TemporalAntialiasing));
    }

    internal static GraphicsPipelineDescription Describe(GraphicsAtmosphereSettings atmosphere, bool scaled, bool occlusion = false)
    {
        var shaders = GraphicsShaders.Default;
        var vertex = shaders.Compile(Vertex, GraphicsShaderStage.Vertex, "VSMain", "SceneCompositeVertex.hlsl");
        var pixel = shaders.Compile((atmosphere.Enabled ? atmosphere.LocalHaze?.ShaderConstants() ?? "" : "") +
            (scaled ? "#define UPSAMPLE 1\n" : "#define UPSAMPLE 0\n") +
            (atmosphere.Enabled ? "#define ATMOSPHERE 1\n" : "#define ATMOSPHERE 0\n") +
            (occlusion ? "#define OCCLUSION 1\n" : "") + Pixel, GraphicsShaderStage.Pixel, "PSMain", "SceneCompositePixel.hlsl");
        return new(vertex, pixel)
        {
            CullMode = GraphicsCullMode.None, PixelTextureCount = occlusion ? 3 : atmosphere.Enabled || scaled ? 2 : 1,
            DepthEnabled = scaled, DepthAlwaysPass = scaled,
            VertexRootConstantCount = ConstantCount
        };
    }
}
