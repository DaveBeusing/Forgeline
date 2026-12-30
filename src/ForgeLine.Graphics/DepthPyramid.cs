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
        ArgumentNullException.ThrowIfNull(depth);
        Build(context, depth, depth.Description.Width, depth.Description.Height, farthestIsSmallest);
    }

    private void Build(IGraphicsCommandContext context, IGraphicsWritableTexture depth, int width, int height, bool farthestIsSmallest)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(depth);
        GraphicsWritableTextureDescription description = depth.Description;
        if (description.Format != GraphicsWritableTextureFormat.R32Float) throw new ArgumentException("A depth pyramid needs R32Float.", nameof(depth));
        int mips = Math.Min(description.MipCount, GraphicsWritableTextureDescription.FullMipCount(width, height));
        if (mips == 1) return;
        context.SetComputePipeline(_pipeline);
        for (int mip = 1; mip < mips; mip++)
        {
            (int sourceWidth, int sourceHeight) = (width, height);
            (width, height) = (Math.Max(1, width / 2), Math.Max(1, height / 2));
            context.SetComputeConstants([(uint)sourceWidth, (uint)sourceHeight, (uint)width, (uint)height,
                farthestIsSmallest ? 1u : 0u]);
            context.SetComputeTexture(0, depth, mip - 1);
            context.SetComputeWritableTexture(0, depth, mip);
            context.Dispatch((width + GroupSize - 1) / GroupSize, (height + GroupSize - 1) / GroupSize);
        }
    }

    /// <summary>Fills all mips from the depth that the world has drawn so far. The first mip has half its size and may be larger; then only a part is filled.</summary>
    public void BuildFromScene(IGraphicsCommandContext context, IGraphicsWritableTexture depth)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(depth);
        (int width, int height) = context.SceneDepthSize;
        GraphicsWritableTextureDescription description = depth.Description;
        (int filledWidth, int filledHeight) = (Math.Max(1, width / 2), Math.Max(1, height / 2));
        if (description.Width < filledWidth || description.Height < filledHeight)
            throw new ArgumentException("The first mip needs half the size of the scene.", nameof(depth));
        context.BeginSceneDepthReading();
        context.SetComputePipeline(_pipeline);
        context.SetComputeConstants([(uint)width, (uint)height, (uint)filledWidth, (uint)filledHeight, 1u]);
        context.SetComputeSceneDepth(0);
        context.SetComputeWritableTexture(0, depth);
        context.Dispatch((filledWidth + GroupSize - 1) / GroupSize, (filledHeight + GroupSize - 1) / GroupSize);
        context.EndSceneDepthReading();
        Build(context, depth, filledWidth, filledHeight, farthestIsSmallest: true);
    }

    public void Dispose() => _pipeline.Dispose();
}
