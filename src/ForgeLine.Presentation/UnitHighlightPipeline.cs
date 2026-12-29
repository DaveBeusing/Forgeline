using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>Flat unit colors for hidden silhouettes and outlines. Neither pipeline writes depth.</summary>
internal static class UnitHighlightPipeline
{
    // ViewProjection and the camera position.
    internal const int RootConstantCount = 20;

    internal static IGraphicsPipeline Create(IGraphicsPipelineFactory graphics, bool hiddenOnly, bool posed = false)
    {
        var elements = new List<GraphicsVertexElement> { new("POSITION", 0, GraphicsVertexElementFormat.Float3, 0) };
        for (int row = 0; row < 4; row++) elements.Add(PerInstance("INSTANCEWORLD", row, row * 16));
        elements.Add(PerInstance("INSTANCECOLOR", 0, 64));
        elements.Add(PerInstance("INSTANCEMATERIAL", 0, 80));
        if (posed) elements.AddRange(SimpleInstanceRenderer.PosedElements);
        return graphics.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            PresentationShaders.Vertex("UnitHighlight.vs.hlsl", "UnitHighlightVertex.hlsl", posed ? SimpleInstanceRenderer.PosedDefine : ""),
            PresentationShaders.Pixel("UnitHighlight.ps.hlsl", "UnitHighlightPixel.hlsl", PresentationShaders.SceneDefines(graphics)))
        {
            TargetFormat = PresentationShaders.SceneFormat(graphics),
            VertexElements = elements,
            VertexShaderBuffer = posed,
            VertexRootConstantCount = RootConstantCount,
            DepthEnabled = true,
            DepthTest = hiddenOnly ? GraphicsDepthTest.HiddenReadOnly : GraphicsDepthTest.VisibleReadOnly
        });

        static GraphicsVertexElement PerInstance(string semantic, int index, int offset) =>
            new(semantic, index, GraphicsVertexElementFormat.Float4, offset, 1, GraphicsVertexInputRate.PerInstance, 1);
    }
}
