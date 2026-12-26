using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

internal static class DirectionalShadowCasterPipeline
{
    internal static IGraphicsPipeline Create(IGraphicsPipelineFactory graphics, bool instanced)
    {
        var elements = new List<GraphicsVertexElement> { new("POSITION", 0, GraphicsVertexElementFormat.Float3, 0) };
        if (instanced)
            for (int row = 0; row < 4; row++) elements.Add(new("INSTANCEWORLD", row, GraphicsVertexElementFormat.Float4,
                row * 16, 1, GraphicsVertexInputRate.PerInstance, 1));
        return graphics.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            PresentationShaders.Vertex("ShadowCaster.vs.hlsl", "DirectionalCasterVertex.hlsl", instanced ? "#define INSTANCED 1\n" : "#define INSTANCED 0\n"),
            PresentationShaders.Pixel("ShadowCaster.ps.hlsl", "DirectionalCasterPixel.hlsl"))
        {
            TargetFormat = GraphicsFrameTargetFormat.Depth32Float, DepthEnabled = true,
            CullMode = GraphicsCullMode.None, VertexRootConstantCount = 16, VertexElements = elements
        });
    }
}
