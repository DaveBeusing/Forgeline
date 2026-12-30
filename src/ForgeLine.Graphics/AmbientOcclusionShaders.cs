namespace ForgeLine.Graphics;

/// <summary>The two passes of the ambient occlusion: a noisy one at half resolution and one that smooths it.</summary>
public static class AmbientOcclusionShaders
{
    internal const int ConstantCount = 8, SmoothingConstantCount = ConstantCount + 4;

    public static IGraphicsPipeline CreateSearch(IGraphicsPipelineFactory graphics)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        GraphicsAmbientOcclusionSettings settings = graphics.AmbientOcclusion;
        return Create(graphics, "AmbientOcclusion.ps.hlsl", "AmbientOcclusionPixel.hlsl", $"#define SLICES {settings.Slices}\n#define STEPS {settings.Steps}\n",
            1, GraphicsFrameTargetFormat.Rg16Float);
    }

    public static IGraphicsPipeline CreateSmoothing(IGraphicsPipelineFactory graphics) =>
        Create(graphics, "AmbientOcclusionSmoothing.ps.hlsl", "AmbientOcclusionSmoothingPixel.hlsl",
            graphics?.AmbientOcclusion.ContactShadows == true ? "#define CONTACT 1\n" : "", 2,
            graphics?.AmbientOcclusion.ContactShadows == true ? GraphicsFrameTargetFormat.Rg8Unorm : GraphicsFrameTargetFormat.R8Unorm);

    private static IGraphicsPipeline Create(IGraphicsPipelineFactory graphics, string pixel, string name, string defines,
        int textures, GraphicsFrameTargetFormat format)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        bool contact = format == GraphicsFrameTargetFormat.Rg8Unorm;
        var assembly = typeof(AmbientOcclusionShaders).Assembly;
        return graphics.CreateGraphicsPipeline(new(
            GraphicsShaders.Default.Compile((contact ? defines : "") + GraphicsShaderText.Read(assembly, "AmbientOcclusion.vs.hlsl"), GraphicsShaderStage.Vertex, "VSMain", "AmbientOcclusionVertex.hlsl"),
            GraphicsShaders.Default.Compile(defines + GraphicsShaderText.Read(assembly, pixel), GraphicsShaderStage.Pixel, "PSMain", name))
        {
            CullMode = GraphicsCullMode.None, PixelTextureCount = textures, VertexRootConstantCount = contact ? SmoothingConstantCount : ConstantCount, TargetFormat = format
        });
    }
}
