using ForgeLine.Graphics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

internal static class TerrainMaterialPipeline
{
    /// <summary>The view, the debug flags with the camera, the light, and what the vertices need to find their place.</summary>
    internal const int RootConstantCount = 20 + SceneLightingSettings.ShaderConstantCount + 10;
    internal const int ShadowConstantCount = 24;
    internal const int ReflectionConstantCount = RootConstantCount + 2;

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
                VertexElements = Patch(materials: true),
                VertexRootConstantCount =
                    RootConstantCount,
                MaterialTable = true,
                VertexTextures = true,
                CullMode =
                    GraphicsCullMode.None,
                DepthEnabled =
                    true
            });
    }

    /// <summary>Draws patches of the picture again and lets their puddles mirror it.</summary>
    internal static IGraphicsPipeline CreateReflectionPipeline(IGraphicsPipelineFactory graphics, TerrainSurfaceDetailSettings surfaceDetail)
    {
        const string wet = "#define WET_REFLECTION 1\n";
        return graphics.CreateGraphicsPipeline(
            new GraphicsPipelineDescription(
                PresentationShaders.Vertex("Terrain.vs.hlsl", "WetGroundVertex.hlsl", wet),
                PresentationShaders.Pixel("Terrain.ps.hlsl", "WetGroundPixel.hlsl", wet + "#define LINEAR_SCENE 1\n#define DIRECTIONAL_SHADOWS 0\n#define DEBUG_ALPHA -2.0f\n" +
                    TerrainSurfaceShader.Constants(surfaceDetail)))
            {
                SceneDepthReceiver = true, SceneColorReceiver = true, AlphaBlendEnabled = true,
                FadesSurfaceAlpha = graphics.AmbientOcclusion.Enabled && !graphics.TemporalAntialiasing,
                TargetFormat = GraphicsFrameTargetFormat.Rgba16Float,
                VertexElements = Patch(materials: true),
                VertexRootConstantCount = ReflectionConstantCount,
                MaterialTable = true,
                VertexTextures = true,
                CullMode = GraphicsCullMode.None
            });
    }

    /// <summary>Draws the same patches as the picture, only their depth.</summary>
    internal static IGraphicsPipeline CreateShadowPipeline(IGraphicsPipelineFactory graphics)
    {
        return graphics.CreateGraphicsPipeline(
            new GraphicsPipelineDescription(
                PresentationShaders.Vertex("TerrainShadow.vs.hlsl", "TerrainShadowVertex.hlsl"),
                PresentationShaders.Pixel("ShadowCaster.ps.hlsl", "DirectionalCasterPixel.hlsl"))
            {
                TargetFormat = GraphicsFrameTargetFormat.Depth32Float,
                VertexElements = Patch(materials: false),
                VertexRootConstantCount = ShadowConstantCount,
                MaterialTable = true,
                VertexTextures = true,
                CullMode = GraphicsCullMode.None,
                DepthEnabled = true
            });
    }

    // The memory of a TerrainPatch.
    private static GraphicsVertexElement[] Patch(bool materials)
    {
        GraphicsVertexElementFormat[] formats =
        [
            GraphicsVertexElementFormat.Float4, GraphicsVertexElementFormat.Float4, GraphicsVertexElementFormat.UInt4, GraphicsVertexElementFormat.UInt4,
            GraphicsVertexElementFormat.UInt4, GraphicsVertexElementFormat.Float4, GraphicsVertexElementFormat.Float4, GraphicsVertexElementFormat.UInt4, GraphicsVertexElementFormat.UInt4
        ];
        return [.. formats.Take(materials ? 9 : 4).Select(static (format, index) =>
            new GraphicsVertexElement("PATCH", index, format, index * 16, 0, GraphicsVertexInputRate.PerInstance, 1))];
    }
}
