using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>Colored triangles in clip space: panels, icons and lines of the interface.</summary>
internal static class FlatColorPipeline
{
    internal static IGraphicsPipeline Create(IGraphicsPipelineFactory graphics,
        GraphicsCullMode cullMode = GraphicsCullMode.None) =>
        graphics.CreateGraphicsPipeline(new(
            PresentationShaders.Vertex("FlatColor.vs.hlsl", "FlatColorVertex.hlsl"),
            PresentationShaders.Pixel("FlatColor.ps.hlsl", "FlatColorPixel.hlsl"))
        {
            VertexElements = [new("POSITION", 0, GraphicsVertexElementFormat.Float2, 0), new("COLOR", 0, GraphicsVertexElementFormat.Float4, 8)],
            CullMode = cullMode,
            AlphaBlendEnabled = true
        });
}
