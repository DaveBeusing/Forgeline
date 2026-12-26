namespace ForgeLine.Graphics;

/// <summary>
/// A compute shader and what it is given. Registers follow from the counts: constants in b0, buffers from t0,
/// writable buffers from u0, textures from t0 in space1 and writable textures from u0 in space1. Two samplers are always there:
/// s0 filters between pixels and s1 takes the nearest one; both stop at the edge.
/// </summary>
public sealed record GraphicsComputePipelineDescription
{
    public const int MaximumSlots = 8;
    public const int MaximumConstants = 32;

    public GraphicsComputePipelineDescription(GraphicsShaderBytecode shader) => Shader = shader;

    public GraphicsShaderBytecode Shader { get; init; }
    /// <summary>Number of 32-bit values.</summary>
    public int ConstantCount { get; init; }
    /// <summary>Structured or byte-address buffers. The shader decides how it reads the bytes and must stay inside the buffer.</summary>
    public int BufferCount { get; init; }
    public int WritableBufferCount { get; init; }
    public int TextureCount { get; init; }
    public int WritableTextureCount { get; init; }

    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Shader);
        if (Shader.Stage != GraphicsShaderStage.Compute) throw new ArgumentException("A compute pipeline needs a compute shader.", nameof(Shader));
        Check(ConstantCount, MaximumConstants, nameof(ConstantCount));
        Check(BufferCount, MaximumSlots, nameof(BufferCount));
        Check(WritableBufferCount, MaximumSlots, nameof(WritableBufferCount));
        Check(TextureCount, MaximumSlots, nameof(TextureCount));
        Check(WritableTextureCount, MaximumSlots, nameof(WritableTextureCount));
        // A root signature holds 64 values: one per constant and table, two per buffer.
        if (ConstantCount + 2 * (BufferCount + WritableBufferCount) + TextureCount + WritableTextureCount > 64)
            throw new ArgumentException("The compute pipeline binds more than a root signature can hold.");
    }

    private static void Check(int value, int maximum, string name)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value, name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, maximum, name);
    }
}

public interface IGraphicsComputePipeline : IDisposable
{
    GraphicsComputePipelineDescription Description { get; }
}
