namespace ForgeLine.Graphics;

/// <summary>Lays the smoke of half resolution over the scene and keeps the edges of what stands in front of it.</summary>
public static class SmokeLayerShader
{
    public static IGraphicsPipeline Create(IGraphicsPipelineFactory graphics)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        string text = GraphicsShaderText.Read(typeof(SmokeLayerShader).Assembly, "SmokeLayer.hlsl");
        return graphics.CreateGraphicsPipeline(new(
            GraphicsShaders.Default.Compile(text, GraphicsShaderStage.Vertex, "VSMain", "SmokeLayerVertex.hlsl"),
            GraphicsShaders.Default.Compile(text, GraphicsShaderStage.Pixel, "PSMain", "SmokeLayerPixel.hlsl"))
        {
            CullMode = GraphicsCullMode.None, PixelTextureCount = 2, VertexRootConstantCount = 4, AlphaBlendEnabled = true, OverlaysLayer = true,
            FadesSurfaceAlpha = GpuParticleRenderer.CoversSkyLight(graphics), TargetFormat = GraphicsFrameTargetFormat.Rgba16Float
        });
    }
}
