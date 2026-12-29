using ForgeLine.Graphics;
namespace ForgeLine.Presentation.Tests.RenderSubmission;
internal static class SubmissionGraphics
{
    internal sealed class FakeGraphicsDevice : IGraphicsDevice
    {
        public GraphicsDirectionalShadowSettings DirectionalShadows { get; set; }
        public bool TemporalAntialiasing { get; set; }
        public bool CaptureUploads { get; set; }
        /// <summary>Lets instance data be written into the buffer directly, like upload memory of a real device.</summary>
        public bool MapsUploads { get; set; }
        public int MappedWrites { get; set; }
        public long CompletedFence { get; set; }
        public bool ValidateFences { get; set; }
        public int FailBufferCreation { get; set; }
        public List<FakeGraphicsBuffer> Buffers { get; } = [];
        public List<FakeGraphicsPipeline> Pipelines { get; } = [];
        public ulong PresentedFrameCount { get; set; }
        public GraphicsDiagnostics Diagnostics =>
            throw new NotSupportedException();

        public IGraphicsPipeline CreateGraphicsPipeline(
            GraphicsPipelineDescription description)
        {
            var pipeline = new FakeGraphicsPipeline(description);
            Pipelines.Add(pipeline);
            return pipeline;
        }

        public IGraphicsTexture CreateTexture(GraphicsTextureData texture) => new FakeGraphicsTexture(texture.Description);

        public TestMaterials Materials { get; } = new();
        public IGraphicsMaterial CreateMaterial(GraphicsMaterialDescription description) => Materials.Create(description);

        public IGraphicsBuffer CreateBuffer(
            GraphicsBufferDescription description)
        {
            if (FailBufferCreation == Buffers.Count + 1)
            {
                throw new InvalidOperationException("controlled buffer allocation failure");
            }
            var buffer = new FakeGraphicsBuffer(description) { CaptureUploads = CaptureUploads, Owner = this };
            Buffers.Add(buffer);
            return buffer;
        }

        public void RenderFrame(
            GraphicsColor clearColor,
            Action<IGraphicsCommandContext>? recordCommands = null)
        {
            recordCommands?.Invoke(
                new FakeGraphicsCommandContext());
        }

        public void Resize(int width, int height)
        {
        }

        public void WaitForIdle()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeGraphicsTexture(GraphicsTextureDescription description) : IGraphicsTexture
    {
        public GraphicsTextureDescription Description => description;
        public void Dispose() { }
    }

    internal sealed class FakeGraphicsPipeline : IGraphicsPipeline
    {
        public int DisposeCount { get; private set; }
        public FakeGraphicsPipeline(
            GraphicsPipelineDescription description)
        {
            Description = description;
        }

        public GraphicsPipelineDescription Description { get; }

        public void Dispose()
        {
            DisposeCount++;
        }
    }

    internal sealed class FakeGraphicsBuffer : IGraphicsBuffer
    {
        public bool CaptureUploads { get; init; }
        public FakeGraphicsDevice? Owner { get; init; }
        public long LastUseFence { get; set; }
        public int WriteCount { get; private set; }
        public byte[] LastUpload { get; private set; } = [];
        public int LastWriteBytes { get; private set; }
        public int DisposeCount { get; private set; }
        public FakeGraphicsBuffer(
            GraphicsBufferDescription description)
        {
            Description = description;
        }

        public GraphicsBufferDescription Description { get; }

        public Memory<byte> MapForWriting(int sizeInBytes)
        {
            if (Owner is not { MapsUploads: true } owner) return default;
            ObjectDisposedException.ThrowIf(DisposeCount != 0, this);
            if (owner.ValidateFences && LastUseFence > owner.CompletedFence) throw new InvalidOperationException("Frame slot is still in flight.");
            owner.MappedWrites++;
            LastUpload = new byte[sizeInBytes];
            // Whoever forgets a byte or reads one back must be noticed.
            LastUpload.AsSpan().Fill(0xCD);
            return LastUpload;
        }

        public void SetData<T>(
            ReadOnlySpan<T> data,
            int offsetInBytes = 0)
            where T : unmanaged
        {
            ObjectDisposedException.ThrowIf(DisposeCount != 0, this);
            if (Owner is { ValidateFences: true } && LastUseFence > Owner.CompletedFence)
                throw new InvalidOperationException("Frame slot is still in flight.");
            WriteCount++;
            LastWriteBytes = data.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
            if (CaptureUploads) LastUpload = System.Runtime.InteropServices.MemoryMarshal.AsBytes(data).ToArray();
        }

        public void Dispose()
        {
            DisposeCount++;
        }
    }

    internal sealed record DrawRecord(IGraphicsBuffer Geometry, IGraphicsBuffer Indices,
        IGraphicsBuffer Instances, IGraphicsPipeline Pipeline, int IndexCount, int InstanceCount,
        int StartIndex, int InstanceOffset, int InstanceStride,
        IReadOnlyDictionary<int, IGraphicsTexture> Textures)
    {
        /// <summary>The joints of all soldiers and, for every squad of the draw, where its own begin now and began before.</summary>
        public (IGraphicsBuffer Buffer, int Offset)? Joints { get; init; }
        public (IGraphicsBuffer Buffer, int Offset) Poses { get; init; }

        /// <summary>The bytes of the joints that the draw reads, squad by squad.</summary>
        public byte[] PoseOf(int squad, int joints, bool earlier = false)
        {
            int number = System.Runtime.InteropServices.MemoryMarshal.Read<int>(((FakeGraphicsBuffer)Poses.Buffer).LastUpload.AsSpan(Poses.Offset + squad * 8 + (earlier ? 4 : 0)));
            return ((FakeGraphicsBuffer)Joints!.Value.Buffer).LastUpload.AsSpan(Joints.Value.Offset + number * 48, joints * 48).ToArray();
        }
    }

    internal sealed class FakeGraphicsCommandContext :
        IGraphicsCommandContext
    {
        public int Width => 1600;

        public int Height => 900;

        public int FrameIndex { get; init; }
        public long SubmissionFence { get; init; }
        public bool CaptureDraws { get; init; }
        public List<DrawRecord> Draws { get; } = [];
        private IGraphicsBuffer? _instances;
        private IGraphicsBuffer? _geometry;
        private IGraphicsBuffer? _indices;
        private (IGraphicsBuffer Buffer, int Offset) _joints, _poses;
        private int _instanceOffset;
        private int _instanceStride;
        private IGraphicsPipeline? _pipeline;
        public int TotalInstances { get; private set; }

        public int IndexedDrawCalls { get; private set; }

        public int LastInstanceCount { get; private set; }

        public Dictionary<int, IGraphicsTexture> PixelTextures { get; } = [];

        public void SetPixelTexture(int slot, IGraphicsTexture texture)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(slot);
            ArgumentNullException.ThrowIfNull(texture);
            PixelTextures[slot] = texture;
        }

        public void SetViewport(
            float x,
            float y,
            float width,
            float height)
        {
        }

        public void SetScissor(
            int left,
            int top,
            int right,
            int bottom)
        {
        }

        public void SetPipeline(IGraphicsPipeline pipeline)
        {
            _pipeline = pipeline;
        }

        public void SetVertexBuffer(
            IGraphicsBuffer buffer,
            int strideInBytes,
            int offsetInBytes = 0,
            int inputSlot = 0)
        {
            if (inputSlot == 0) _geometry = buffer;
            else if (inputSlot == 3) _poses = (buffer, offsetInBytes);
            else if (inputSlot == 1) { _instances = buffer; _instanceOffset = offsetInBytes; _instanceStride = strideInBytes; }
        }

        public void SetIndexBuffer(
            IGraphicsBuffer buffer,
            GraphicsIndexFormat format,
            int offsetInBytes = 0)
        {
            _indices = buffer;
        }

        public void SetVertexShaderBuffer(IGraphicsBuffer buffer, int offsetInBytes = 0) => _joints = (buffer, offsetInBytes);
        public void SetVertexConstants(
            ReadOnlySpan<float> values)
        {
        }

        public void Draw(
            int vertexCount,
            int startVertex = 0)
        {
        }

        public void DrawIndexed(
            int indexCount,
            int startIndex = 0,
            int baseVertex = 0)
        {
            IndexedDrawCalls++;
        }

        public void DrawIndexedInstanced(
            int indexCount,
            int instanceCount,
            int startIndex = 0,
            int baseVertex = 0,
            int startInstance = 0)
        {
            IndexedDrawCalls++;
            TotalInstances += instanceCount;
            if (_instances is FakeGraphicsBuffer buffer) buffer.LastUseFence = SubmissionFence;
            if (CaptureDraws) Draws.Add(new(_geometry!, _indices!, _instances!, _pipeline!,
                indexCount, instanceCount, startIndex, _instanceOffset, _instanceStride,
                new Dictionary<int, IGraphicsTexture>(PixelTextures))
                { Joints = _pipeline!.Description.VertexShaderBuffer ? _joints : null, Poses = _poses });
            LastInstanceCount =
                instanceCount;
        }
    }
}
