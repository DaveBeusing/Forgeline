namespace ForgeLine.Graphics;

/// <summary>Copies the scene for water and wet ground, which mirror it. They find their reflections with SceneReflection.hlsli.</summary>
public static class SceneReflectionShader
{
    internal const int ConstantCount = 4;

    public static IGraphicsPipeline CreateCopy(IGraphicsPipelineFactory graphics)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        string text = GraphicsShaderText.Read(typeof(SceneReflectionShader).Assembly, "ReflectionCopy.hlsl");
        return graphics.CreateGraphicsPipeline(new(
            GraphicsShaders.Default.Compile(text, GraphicsShaderStage.Vertex, "VSMain", "ReflectionCopyVertex.hlsl"),
            GraphicsShaders.Default.Compile(text, GraphicsShaderStage.Pixel, "PSMain", "ReflectionCopyPixel.hlsl"))
        {
            CullMode = GraphicsCullMode.None, PixelTextureCount = 1, VertexRootConstantCount = ConstantCount,
            TargetFormat = GraphicsFrameTargetFormat.Rgba16Float
        });
    }
}
