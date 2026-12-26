using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>Draws a frame of the studio video.</summary>
public static class StudioVideoPipeline
{
    public static IGraphicsPipeline Create(IGraphicsPipelineFactory graphics)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        return graphics.CreateGraphicsPipeline(new(
            PresentationShaders.Vertex("StudioVideo.vs.hlsl", "StudioVideoVertex.hlsl"),
            PresentationShaders.Pixel("StudioVideo.ps.hlsl", "StudioVideoPixel.hlsl"))
        {
            VertexElements = [new("POSITION", 0, GraphicsVertexElementFormat.Float2, 0),
                new("TEXCOORD", 0, GraphicsVertexElementFormat.Float2, 8),
                new("COLOR", 0, GraphicsVertexElementFormat.Float4, 16)],
            PixelTextureCount = 1, DepthEnabled = false, CullMode = GraphicsCullMode.None
        });
    }
}
