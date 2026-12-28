using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>Writes how far moving objects went on the screen since the last picture. Changes neither color nor depth.</summary>
internal static class InstanceMotionPipeline
{
    // The view projection of this picture and of the one before.
    internal const int RootConstantCount = 32;

    internal static IGraphicsPipeline Create(IGraphicsPipelineFactory graphics, bool posed = false)
    {
        var elements = new List<GraphicsVertexElement> { new("POSITION", 0, GraphicsVertexElementFormat.Float3, 0) };
        for (int row = 0; row < 4; row++) elements.Add(PerInstance("INSTANCEWORLD", row, row * 16));
        for (int row = 0; row < 4; row++) elements.Add(PerInstance("EARLIERWORLD", row, 64 + row * 16));
        if (posed) elements.AddRange(SimpleInstanceRenderer.PosedElements);
        return graphics.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            PresentationShaders.Vertex("InstanceMotion.vs.hlsl", "InstanceMotionVertex.hlsl", posed ? SimpleInstanceRenderer.PosedDefine : ""),
            PresentationShaders.Pixel("InstanceMotion.ps.hlsl", "InstanceMotionPixel.hlsl", ""))
        {
            TargetFormat = GraphicsFrameTargetFormat.Rg16Float,
            VertexElements = elements,
            VertexShaderBuffer = posed,
            VertexRootConstantCount = RootConstantCount,
            DepthEnabled = true,
            DepthTest = GraphicsDepthTest.VisibleReadOnly
        });

        static GraphicsVertexElement PerInstance(string semantic, int index, int offset) =>
            new(semantic, index, GraphicsVertexElementFormat.Float4, offset, 1, GraphicsVertexInputRate.PerInstance, 1);
    }
}
