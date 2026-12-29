using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>
/// Draws distant trees and houses as cards that turn to the camera and show a picture of the object from about this direction,
/// lit with its normals and placed at its depth. See <see cref="ForgeLine.Assets.ViewCard"/>.
/// </summary>
internal static class ViewCardPipeline
{
    internal static IGraphicsPipeline Create(IGraphicsPipelineFactory graphics, WorldEnvironmentSettings environment, bool foliage)
    {
        environment = environment with { DrawsFoliage = foliage };
        using IGraphicsPipeline material = InstanceMaterialPipeline.CreateTexturedPipeline(graphics, environment);
        return graphics.CreateGraphicsPipeline(material.Description with
        {
            VertexShader = PresentationShaders.Vertex("ViewCard.vs.hlsl", "ViewCardVertex.hlsl"),
            PixelShader = PresentationShaders.Pixel("ViewCard.ps.hlsl", "ViewCardPixel.hlsl", environment.ShaderConstants() + PresentationShaders.SceneDefines(graphics)),
            CullMode = GraphicsCullMode.None
        });
    }
}
