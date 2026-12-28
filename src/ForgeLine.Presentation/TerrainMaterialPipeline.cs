using ForgeLine.Graphics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

internal static class TerrainMaterialPipeline
{
    /// <summary>The view, the debug flags with the camera, and the light.</summary>
    internal const int RootConstantCount = 20 + SceneLightingSettings.ShaderConstantCount;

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
                LocalLightReceiver = environment.ReceivesLocalLights,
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
                        32),
                    PerChunk(0, GraphicsVertexElementFormat.UInt4),
                    PerChunk(1, GraphicsVertexElementFormat.UInt4),
                    PerChunk(2, GraphicsVertexElementFormat.Float4),
                    PerChunk(3, GraphicsVertexElementFormat.Float4),
                    PerChunk(4, GraphicsVertexElementFormat.UInt4)
                ],
                VertexRootConstantCount =
                    RootConstantCount,
                MaterialTable = true,
                CullMode =
                    GraphicsCullMode.None,
                DepthEnabled =
                    true
            });

        static GraphicsVertexElement PerChunk(int index, GraphicsVertexElementFormat format) =>
            new("CHUNK", index, format, index * 16, 1, GraphicsVertexInputRate.PerInstance, 1);
    }

}
