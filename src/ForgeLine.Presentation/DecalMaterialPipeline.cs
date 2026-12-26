using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>The textured instance material for ground marks: it blends smoothly over the surface and keeps its depth.</summary>
internal static class DecalMaterialPipeline
{
    internal static IGraphicsPipeline Create(IGraphicsPipelineFactory graphics, WorldEnvironmentSettings environment)
    {
        using IGraphicsPipeline material = InstanceMaterialPipeline.CreateTexturedPipeline(
            graphics, environment with { DrawsDecals = true });
        return graphics.CreateGraphicsPipeline(material.Description with
        {
            DepthTest = GraphicsDepthTest.VisibleReadOnly,
            AlphaBlendEnabled = true
        });
    }
}
