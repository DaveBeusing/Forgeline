using ForgeLine.Graphics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

internal static class InstanceMaterialPipeline
{
    private const int MatrixRootConstantCount = 16;
    private const int RootConstantCount = MatrixRootConstantCount + SceneLightingSettings.ShaderConstantCount + 5;

    internal static IGraphicsPipeline CreatePipeline(
        IGraphicsPipelineFactory graphics, WorldEnvironmentSettings environment)
    {
        GraphicsShaderBytecode vertexShader = PresentationShaders.Vertex("Instance.vs.hlsl", "InstanceVertex.hlsl");
        GraphicsShaderBytecode pixelShader = PresentationShaders.Pixel("Instance.ps.hlsl", "InstancePixel.hlsl",
            environment.ShaderConstants() + PresentationShaders.SceneDefines(graphics));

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
                        "INSTANCEWORLD",
                        0,
                        GraphicsVertexElementFormat.Float4,
                        0,
                        1,
                        GraphicsVertexInputRate.PerInstance,
                        1),
                    new GraphicsVertexElement(
                        "INSTANCEWORLD",
                        1,
                        GraphicsVertexElementFormat.Float4,
                        16,
                        1,
                        GraphicsVertexInputRate.PerInstance,
                        1),
                    new GraphicsVertexElement(
                        "INSTANCEWORLD",
                        2,
                        GraphicsVertexElementFormat.Float4,
                        32,
                        1,
                        GraphicsVertexInputRate.PerInstance,
                        1),
                    new GraphicsVertexElement(
                        "INSTANCEWORLD",
                        3,
                        GraphicsVertexElementFormat.Float4,
                        48,
                        1,
                        GraphicsVertexInputRate.PerInstance,
                        1),
                    new GraphicsVertexElement(
                        "INSTANCECOLOR",
                        0,
                        GraphicsVertexElementFormat.Float4,
                        64,
                        1,
                        GraphicsVertexInputRate.PerInstance,
                        1)
                ],
                VertexRootConstantCount =
                    RootConstantCount,
                DepthEnabled =
                    true
            });
    }

    internal static IGraphicsPipeline CreateTexturedPipeline(
        IGraphicsPipelineFactory graphics, WorldEnvironmentSettings environment, bool foliage = false)
    {
        GraphicsShaderBytecode vertexShader = PresentationShaders.Vertex("InstanceMaterial.vs.hlsl", "InstanceMaterialVertex.hlsl");
        GraphicsShaderBytecode pixelShader = PresentationShaders.Pixel("InstanceMaterial.ps.hlsl", "InstanceMaterialPixel.hlsl",
            (foliage ? "#define FOLIAGE 1\n" : "") + environment.ShaderConstants() + PresentationShaders.SceneDefines(graphics));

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
                        "TANGENT",
                        0,
                        GraphicsVertexElementFormat.Float4,
                        32),
                    new GraphicsVertexElement(
                        "INSTANCEWORLD",
                        0,
                        GraphicsVertexElementFormat.Float4,
                        0,
                        1,
                        GraphicsVertexInputRate.PerInstance,
                        1),
                    new GraphicsVertexElement(
                        "INSTANCEWORLD",
                        1,
                        GraphicsVertexElementFormat.Float4,
                        16,
                        1,
                        GraphicsVertexInputRate.PerInstance,
                        1),
                    new GraphicsVertexElement(
                        "INSTANCEWORLD",
                        2,
                        GraphicsVertexElementFormat.Float4,
                        32,
                        1,
                        GraphicsVertexInputRate.PerInstance,
                        1),
                    new GraphicsVertexElement(
                        "INSTANCEWORLD",
                        3,
                        GraphicsVertexElementFormat.Float4,
                        48,
                        1,
                        GraphicsVertexInputRate.PerInstance,
                        1),
                    new GraphicsVertexElement(
                        "INSTANCECOLOR",
                        0,
                        GraphicsVertexElementFormat.Float4,
                        64,
                        1,
                        GraphicsVertexInputRate.PerInstance,
                        1),
                    new GraphicsVertexElement(
                        "INSTANCEMATERIAL",
                        0,
                        GraphicsVertexElementFormat.Float4,
                        80,
                        1,
                        GraphicsVertexInputRate.PerInstance,
                        1),
                    new GraphicsVertexElement(
                        "INSTANCEMATERIAL",
                        1,
                        GraphicsVertexElementFormat.Float4,
                        96,
                        1,
                        GraphicsVertexInputRate.PerInstance,
                        1)
                ],
                VertexRootConstantCount =
                    RootConstantCount,
                PixelTextureCount =
                    4,
                // Imported glTF surfaces use counterclockwise outward winding. Leaves are visible from both sides.
                CullMode = foliage ? GraphicsCullMode.None : GraphicsCullMode.Clockwise,
                DepthEnabled =
                    true
            });
    }

}
