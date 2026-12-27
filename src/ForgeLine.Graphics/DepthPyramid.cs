namespace ForgeLine.Graphics;

/// <summary>
/// Fills the smaller mips of a depth picture with the farthest depth below each pixel. One look at a mip then tells whether
/// a whole area is hidden.
/// </summary>
public sealed class DepthPyramid : IDisposable
{
    private const int GroupSize = 8;
    private readonly IGraphicsComputePipeline _pipeline;

    public DepthPyramid(IGraphicsPipelineFactory graphics, IShaderCompiler? compiler = null)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        string source = GraphicsShaderText.Read(typeof(DepthPyramid).Assembly, "DepthPyramid.cs.hlsl");
        _pipeline = graphics.CreateComputePipeline(new((compiler ?? GraphicsShaders.Default)
            .Compile(source, GraphicsShaderStage.Compute, "CSMain", "DepthPyramid.cs.hlsl"))
        {
            ConstantCount = 5, TextureCount = 1, WritableTextureCount = 1
        });
    }

    /// <summary>The first mip holds the depth. All others are written.</summary>
    /// <param name="farthestIsSmallest">True for reversed depth, where zero is the farthest.</param>
    public void Build(IGraphicsCommandContext context, IGraphicsWritableTexture depth, bool farthestIsSmallest)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(depth);
        GraphicsWritableTextureDescription description = depth.Description;
        if (description.Format != GraphicsWritableTextureFormat.R32Float) throw new ArgumentException("A depth pyramid needs R32Float.", nameof(depth));
        if (description.MipCount == 1) return;
        context.SetComputePipeline(_pipeline);
        for (int mip = 1; mip < description.MipCount; mip++)
        {
            int width = description.MipWidth(mip), height = description.MipHeight(mip);
            context.SetComputeConstants([(uint)description.MipWidth(mip - 1), (uint)description.MipHeight(mip - 1), (uint)width, (uint)height,
                farthestIsSmallest ? 1u : 0u]);
            context.SetComputeTexture(0, depth, mip - 1);
            context.SetComputeWritableTexture(0, depth, mip);
            context.Dispatch((width + GroupSize - 1) / GroupSize, (height + GroupSize - 1) / GroupSize);
        }
    }

    /// <summary>Fills all mips from the depth that the world has drawn so far. The first mip has half its size.</summary>
    public void BuildFromScene(IGraphicsCommandContext context, IGraphicsWritableTexture depth)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(depth);
        (int width, int height) = context.SceneDepthSize;
        GraphicsWritableTextureDescription description = depth.Description;
        if (description.Width != Math.Max(1, width / 2) || description.Height != Math.Max(1, height / 2))
            throw new ArgumentException("The first mip needs half the size of the scene.", nameof(depth));
        context.BeginSceneDepthReading();
        context.SetComputePipeline(_pipeline);
        context.SetComputeConstants([(uint)width, (uint)height, (uint)description.Width, (uint)description.Height, 1u]);
        context.SetComputeSceneDepth(0);
        context.SetComputeWritableTexture(0, depth);
        context.Dispatch((description.Width + GroupSize - 1) / GroupSize, (description.Height + GroupSize - 1) / GroupSize);
        context.EndSceneDepthReading();
        Build(context, depth, farthestIsSmallest: true);
    }

    public void Dispose() => _pipeline.Dispose();
}
