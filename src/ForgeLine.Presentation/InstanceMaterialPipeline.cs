using ForgeLine.Graphics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

internal static class InstanceMaterialPipeline
{
    private const int MatrixRootConstantCount = 16;
    private const int RootConstantCount = MatrixRootConstantCount + SceneLightingSettings.ShaderConstantCount + 6;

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

    /// <param name="posed">Moves the vertices with the joints of soldiers.</param>
    internal static IGraphicsPipeline CreateTexturedPipeline(
        IGraphicsPipelineFactory graphics, WorldEnvironmentSettings environment, bool posed = false)
    {
        string fine = environment is { FineSurfaces: true, DrawsDecals: false, DrawsFoliage: false } ? "#define FINE_SURFACES 1\n" : "";
        GraphicsShaderBytecode vertexShader = PresentationShaders.Vertex("InstanceMaterial.vs.hlsl", "InstanceMaterialVertex.hlsl",
            fine + (posed ? SimpleInstanceRenderer.PosedDefine : ""));
        GraphicsShaderBytecode pixelShader = PresentationShaders.Pixel("InstanceMaterial.ps.hlsl", "InstanceMaterialPixel.hlsl",
            fine + environment.ShaderConstants() + PresentationShaders.SceneDefines(graphics));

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
                        GraphicsVertexElementFormat.UInt4,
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
                        1),
                    .. posed ? SimpleInstanceRenderer.PosedElements : []
                ],
                VertexShaderBuffer = posed,
                VertexRootConstantCount =
                    RootConstantCount,
                MaterialTable = true,
                // Imported glTF surfaces use counterclockwise outward winding.
                CullMode = GraphicsCullMode.Clockwise,
                DepthEnabled =
                    true
            });
    }

}
