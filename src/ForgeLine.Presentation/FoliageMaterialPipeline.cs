using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>The textured instance material for trees and shrubs: it cuts out the leaves and shows them from both sides.</summary>
internal static class FoliageMaterialPipeline
{
    internal static IGraphicsPipeline Create(IGraphicsPipelineFactory graphics, WorldEnvironmentSettings environment)
    {
        using IGraphicsPipeline material = InstanceMaterialPipeline.CreateTexturedPipeline(
            graphics, environment with { DrawsFoliage = true });
        return graphics.CreateGraphicsPipeline(material.Description with { CullMode = GraphicsCullMode.None });
    }
}
