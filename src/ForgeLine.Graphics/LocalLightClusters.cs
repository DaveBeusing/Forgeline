namespace ForgeLine.Graphics;

/// <summary>Creates the compute step that enters the lights or the marks of a frame into the clusters of the picture.</summary>
public static class LocalLightClusters
{
    internal const int GroupSize = 32;

    public static IGraphicsComputePipeline CreatePipeline(IGraphicsPipelineFactory graphics)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        return graphics.CreateComputePipeline(new(GraphicsShaders.Default.Compile(
            GraphicsShaderText.Read(typeof(LocalLightClusters).Assembly, "LocalLightClusters.cs.hlsl"), GraphicsShaderStage.Compute, "CSMain", "LocalLightClusters.cs.hlsl"))
        {
            ConstantCount = GraphicsLocalLightFrame.DispatchBytes / 4, WritableBufferCount = 1
        });
    }
}
