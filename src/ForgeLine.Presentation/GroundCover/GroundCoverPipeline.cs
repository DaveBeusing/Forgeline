using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>Draws the blades of the ground cover. They receive light and shadows, but cast none.</summary>
internal static class GroundCoverPipeline
{
    // View projection, scene light, camera position, wind and cover settings.
    internal const int RootConstantCount = 16 + SceneLightingSettings.ShaderConstantCount + 2 + 4 + 4;

    internal static IGraphicsPipeline Create(IGraphicsPipelineFactory graphics, WorldEnvironmentSettings environment)
    {
        return graphics.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            PresentationShaders.Vertex("GroundCover.vs.hlsl", "GroundCoverVertex.hlsl"),
            PresentationShaders.Pixel("GroundCover.ps.hlsl", "GroundCoverPixel.hlsl", environment.ShaderConstants() + PresentationShaders.SceneDefines(graphics)))
        {
            VertexConstantsInBuffer = graphics.DirectionalShadows.Enabled,
            DirectionalShadowReceiver = graphics.DirectionalShadows.Enabled,
            LocalLightReceiver = environment.ReceivesLocalLights,
            TargetFormat = PresentationShaders.SceneFormat(graphics),
            VertexElements =
            [
                new("POSITION", 0, GraphicsVertexElementFormat.Float4, 0),
                new("TEXCOORD", 0, GraphicsVertexElementFormat.Float4, 16),
                PerPatch(0, GraphicsVertexElementFormat.Float4), PerPatch(1, GraphicsVertexElementFormat.Float4),
                PerPatch(2, GraphicsVertexElementFormat.UInt4), PerPatch(3, GraphicsVertexElementFormat.UInt4)
            ],
            VertexRootConstantCount = RootConstantCount,
            CullMode = GraphicsCullMode.None,
            DepthEnabled = true
        });

        static GraphicsVertexElement PerPatch(int index, GraphicsVertexElementFormat format) =>
            new("PATCH", index, format, index * 16, 1, GraphicsVertexInputRate.PerInstance, 1);
    }
}
