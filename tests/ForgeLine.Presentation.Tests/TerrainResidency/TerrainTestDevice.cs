using ForgeLine.Graphics;
using ForgeLine.Presentation.TerrainResidency;
using ForgeLine.World;
using System.Runtime.InteropServices;
using Xunit;
using static ForgeLine.Presentation.Tests.RenderSubmission.SubmissionGraphics;

namespace ForgeLine.Presentation.Tests.TerrainResidency;

internal static class TerrainTestWorlds
{
    /// <summary>A square map of 256 m chunks. Without a height it is flat.</summary>
    internal static TerrainWorld Create(int chunksX, int chunksZ, Func<float, float, float>? height = null, int firstX = 0, int firstZ = 0, int samples = 65)
    {
        var chunks = new List<TerrainChunk>();
        for (int z = firstZ; z < firstZ + chunksZ; z++)
        for (int x = firstX; x < firstX + chunksX; x++)
        {
            var heights = new float[samples * samples];
            if (height is not null)
                for (int at = 0; at < heights.Length; at++)
                    heights[at] = height((x + at % samples / (samples - 1f)) * 256, (z + at / samples / (samples - 1f)) * 256);
            chunks.Add(new(new(x, z), new TerrainHeightfield(samples, 256, heights)));
        }
        return new(new() { HeightSamplesPerSide = samples }, chunks);
    }

    /// <summary>Every chunk around the origin lies flat.</summary>
    internal static TerrainWorld Flat(int radius = 2) => Create(radius * 2 + 1, radius * 2 + 1, firstX: -radius, firstZ: -radius);

    /// <summary>Hills up to 60 m with steep banks between them.</summary>
    internal static float Hills(float x, float z) =>
        30 + 22 * MathF.Sin(x * .0061f + 1) * MathF.Cos(z * .0053f) + 6 * MathF.Sin(x * .031f + z * .017f) + 2.2f * MathF.Sin(x * .11f) * MathF.Sin(z * .13f);
}

internal sealed class TerrainTestDevice : IGraphicsDevice
{
    internal FakeGraphicsDevice Inner { get; } = new() { CaptureUploads = true };
    internal List<TerrainTestTexture> Textures { get; } = [];
    internal bool Recording;
    internal int FailTextureCreation;
    private readonly int _owner = Environment.CurrentManagedThreadId;
    private void AssertOwner() { if (_owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("GPU call left its owner."); }
    public bool IsRecording => Recording;
    public GraphicsDirectionalShadowSettings DirectionalShadows => new(DirectionalShadowQuality.High);
    public GraphicsDiagnostics Diagnostics => throw new NotSupportedException();
    public IGraphicsPipeline CreateGraphicsPipeline(GraphicsPipelineDescription description) => Inner.CreateGraphicsPipeline(description);
    public IGraphicsBuffer CreateBuffer(GraphicsBufferDescription description) { AssertOwner(); return Inner.CreateBuffer(description); }
    public IGraphicsMaterial CreateMaterial(GraphicsMaterialDescription description) => Inner.CreateMaterial(description);
    public IGraphicsTexture CreateTexture(GraphicsTextureData data)
    {
        AssertOwner();
        if (FailTextureCreation == Textures.Count + 1) throw new InvalidOperationException("controlled texture allocation failure");
        var texture = new TerrainTestTexture(data, Textures.Count);
        Textures.Add(texture);
        return texture;
    }
    public void RenderFrame(GraphicsColor clear, Action<IGraphicsCommandContext>? record = null) { Recording = true; try { record?.Invoke(new TerrainTestContext()); } finally { Recording = false; } }
    public void Resize(int width, int height) { }
    public void WaitForIdle() { }
    public void Dispose() { }
}

internal sealed class TerrainTestTexture(GraphicsTextureData data, int index) : IGraphicsTexture
{
    public GraphicsTextureDescription Description => data.Description;
    public int TableIndex => index;
    internal GraphicsTextureData Data => data;
    internal int DisposeCount;
    public void Dispose() => DisposeCount++;
}

/// <summary>Remembers every draw of patches.</summary>
internal sealed class TerrainTestContext : IGraphicsCommandContext
{
    internal readonly record struct PatchDraw(IGraphicsPipeline Pipeline, TerrainPatch[] Patches, float[] Constants);

    private IGraphicsPipeline? _pipeline;
    private FakeGraphicsBuffer? _patches;
    private float[] _constants = [];

    public int Width { get; set; } = 1600;
    public int Height { get; set; } = 900;
    public int FrameIndex { get; set; }
    internal List<PatchDraw> Draws { get; } = [];
    internal IGraphicsBuffer? Indices { get; private set; }
    public void SetViewport(float x, float y, float width, float height) { }
    public void SetScissor(int left, int top, int right, int bottom) { }
    public void SetPipeline(IGraphicsPipeline pipeline)
    {
        Assert.True(pipeline.Description.MaterialTable && pipeline.Description.VertexTextures);
        Assert.Equal(0, pipeline.Description.PixelTextureCount);
        _pipeline = pipeline;
    }
    public void SetVertexBuffer(IGraphicsBuffer buffer, int strideInBytes, int offsetInBytes = 0, int inputSlot = 0)
    {
        Assert.Equal((TerrainPatch.SizeInBytes, 0, 0), (strideInBytes, offsetInBytes, inputSlot));
        _patches = (FakeGraphicsBuffer)buffer;
        Assert.Equal(0, _patches.DisposeCount);
    }
    public void SetIndexBuffer(IGraphicsBuffer buffer, GraphicsIndexFormat format, int offsetInBytes = 0) => Indices = buffer;
    public void SetVertexConstants(ReadOnlySpan<float> values)
    {
        Assert.Equal(_pipeline!.Description.VertexRootConstantCount, values.Length);
        _constants = values.ToArray();
    }
    public void SetPixelTexture(int slot, IGraphicsTexture texture) => throw new NotSupportedException();
    public void Draw(int vertexCount, int startVertex = 0) => throw new NotSupportedException();
    public void DrawIndexed(int indexCount, int startIndex = 0, int baseVertex = 0) => throw new NotSupportedException();
    public void DrawIndexedInstanced(int indexCount, int instanceCount, int startIndex = 0, int baseVertex = 0, int startInstance = 0)
    {
        Assert.Equal((TerrainPatch.Indices, 0, 0, 0), (indexCount, startIndex, baseVertex, startInstance));
        Assert.Equal(instanceCount * TerrainPatch.SizeInBytes, _patches!.LastWriteBytes);
        Draws.Add(new(_pipeline!, MemoryMarshal.Cast<byte, TerrainPatch>(_patches.LastUpload).ToArray(), _constants));
    }
}
