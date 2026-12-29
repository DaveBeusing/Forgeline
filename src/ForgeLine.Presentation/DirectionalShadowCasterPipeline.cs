using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

internal static class DirectionalShadowCasterPipeline
{
    internal static IGraphicsPipeline Create(IGraphicsPipelineFactory graphics, bool instanced, bool foliage = false, bool views = false, bool posed = false)
    {
        // Cards need their picture like leaves.
        foliage |= views;
        var elements = new List<GraphicsVertexElement> { new("POSITION", 0, GraphicsVertexElementFormat.Float3, 0) };
        if (foliage) elements.Add(new("TEXCOORD", 0, GraphicsVertexElementFormat.Float2, 24));
        if (views)
        {
            elements.Add(new("NORMAL", 0, GraphicsVertexElementFormat.Float3, 12));
            elements.Add(new("TANGENT", 0, GraphicsVertexElementFormat.Float4, 32));
        }
        if (instanced)
            for (int row = 0; row < 4; row++) elements.Add(new("INSTANCEWORLD", row, GraphicsVertexElementFormat.Float4,
                row * 16, 1, GraphicsVertexInputRate.PerInstance, 1));
        if (posed) elements.AddRange(SimpleInstanceRenderer.PosedElements);
        string leaves = (foliage ? "#define FOLIAGE 1\n" : "") + (views ? "#define VIEWS 1\n" : "");
        return graphics.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            PresentationShaders.Vertex("ShadowCaster.vs.hlsl", "DirectionalCasterVertex.hlsl", (instanced ? "#define INSTANCED 1\n" : "#define INSTANCED 0\n") + leaves + (posed ? SimpleInstanceRenderer.PosedDefine : "")),
            PresentationShaders.Pixel("ShadowCaster.ps.hlsl", "DirectionalCasterPixel.hlsl", leaves))
        {
            TargetFormat = GraphicsFrameTargetFormat.Depth32Float, DepthEnabled = true,
            CullMode = GraphicsCullMode.None, PixelTextureCount = foliage ? 1 : 0, VertexRootConstantCount = 16, VertexElements = elements, VertexShaderBuffer = posed
        });
    }
}
