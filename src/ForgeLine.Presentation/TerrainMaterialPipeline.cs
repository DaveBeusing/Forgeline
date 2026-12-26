using ForgeLine.Graphics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

internal static class TerrainMaterialPipeline
{
    private const int TerrainBaseRootConstantCount = 36;
    private const int TerrainRootConstantCount = TerrainBaseRootConstantCount + SceneLightingSettings.ShaderConstantCount + 1;
    private const int TerrainTextureCount = 13;

    internal static IGraphicsPipeline CreateTerrainPipeline(
        IGraphicsPipelineFactory graphics, TerrainSurfaceDetailSettings surfaceDetail, WorldEnvironmentSettings environment)
    {
        GraphicsShaderBytecode vertexShader = PresentationShaders.Vertex("Terrain.vs.hlsl", "TerrainVertex.hlsl");
        GraphicsShaderBytecode pixelShader = PresentationShaders.Pixel("Terrain.ps.hlsl", "TerrainPixel.hlsl",
            environment.ShaderConstants() + PresentationShaders.SceneDefines(graphics) +
            (graphics.SceneOutput.Enabled ? "#define DEBUG_ALPHA -2.0f\n" : "#define DEBUG_ALPHA 1.0f\n") +
            TerrainSurfaceShader.Constants(surfaceDetail));

        return graphics.CreateGraphicsPipeline(
            new GraphicsPipelineDescription(
                vertexShader,
                pixelShader)
            {
                VertexConstantsInBuffer = graphics.DirectionalShadows.Enabled,
                DirectionalShadowReceiver = graphics.DirectionalShadows.Enabled,
                TargetFormat = PresentationShaders.SceneFormat(graphics),
                VertexElements =
                [
                    new GraphicsVertexElement(
                        "POSITION",
                        0,
                        GraphicsVertexElementFormat.Float3,
                        0),
                    new GraphicsVertexElement(
                        "NORMAL",
                        0,
                        GraphicsVertexElementFormat.Float3,
                        12),
                    new GraphicsVertexElement(
                        "TEXCOORD",
                        0,
                        GraphicsVertexElementFormat.Float2,
                        24),
                    new GraphicsVertexElement(
                        "COLOR",
                        0,
                        GraphicsVertexElementFormat.Float4,
                        32)
                ],
                VertexRootConstantCount =
                    TerrainRootConstantCount,
                PixelTextureCount =
                    TerrainTextureCount,
                CullMode =
                    GraphicsCullMode.None,
                DepthEnabled =
                    true
            });
    }

}
