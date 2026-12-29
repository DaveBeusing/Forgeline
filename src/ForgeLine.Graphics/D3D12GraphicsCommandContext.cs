using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsCommandContext : IGraphicsCommandContext
{
    private readonly D3D12GraphicsDevice _owner;
    private readonly ID3D12GraphicsCommandList _commandList;

    private D3D12GraphicsPipeline? _pipeline;
    private bool _closed, _heapBound;
    private readonly int _outputWidth, _outputHeight;
    internal void Close() => _closed = true;
    private void InvalidatePipelineBindings()
    {
        _pipeline = null;
        _computePipeline = null;
        _heapBound = false;
        _owner.InvalidateTextureBindings();
        _owner.WorldBindingRecorder?.InvalidateRoot();
        _owner.BoundInputTracker?.InvalidateRoot();
        if (_owner.ActivePostFrameTape is { } tape) tape.InvalidateRoot(_owner.ActivePostFrameTapeInvocation);
    }
    private void ValidateRecording()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        _owner.ValidateRecording();
    }

    internal D3D12GraphicsCommandContext(
        D3D12GraphicsDevice owner,
        ID3D12GraphicsCommandList commandList,
        int width,
        int height,
        int frameIndex)
    {
        _owner = owner;
        _owner.InvalidateTextureBindings();
        _commandList = commandList;
        _outputWidth = width;
        _outputHeight = height;
        FrameIndex = frameIndex;
        _owner.TapeOwnerTargets(PostFrameTapeOwnerPostcondition.InitialTargets);
    }

    public int Width => _owner.IsWorldPass ? _owner.WorldWidth : _outputWidth;

    public int Height => _owner.IsWorldPass ? _owner.WorldHeight : _outputHeight;

    public int FrameIndex { get; }

    public void BeginParticlePass() => BeginParticlePass(reflects: false);
    public void BeginParticlePass(bool reflects) { ValidateRecording(); _owner.BeginParticlePass(reflects); _owner.TapeOwnerTargets(PostFrameTapeOwnerPostcondition.ParticleTargets); InvalidatePipelineBindings(); }
    public void EndParticlePass() { ValidateRecording(); _owner.EndParticlePass(); _owner.TapeOwnerTargets(PostFrameTapeOwnerPostcondition.ParticleReturnTargets); InvalidatePipelineBindings(); }

    public bool BeginSmoke()
    {
        ValidateRecording();
        if (!_owner.BeginSmoke()) return false;
        InvalidatePipelineBindings();
        return true;
    }
    public void EndSmoke(System.Numerics.Vector2 depthRange) { ValidateRecording(); _owner.EndSmoke(depthRange); InvalidatePipelineBindings(); }

    public void SetAtmosphereView(GraphicsAtmosphereView view)
    {
        ValidateRecording();
        _owner.SetAtmosphereView(view);
    }

    public void SetTemporalView(GraphicsTemporalView view) { ValidateRecording(); _owner.SetTemporalView(view); }
    public GraphicsMotionCamera? BeginMotionPass()
    {
        ValidateRecording();
        GraphicsMotionCamera? camera = _owner.BeginMotionPass();
        if (camera.HasValue) InvalidatePipelineBindings();
        return camera;
    }
    public void EndMotionPass() { ValidateRecording(); _owner.EndMotionPass(); InvalidatePipelineBindings(); }

    public void SetAmbientOcclusionView(GraphicsAmbientOcclusionView view)
    {
        ValidateRecording();
        _owner.SetAmbientOcclusionView(view);
    }

    public void BeginDirectionalShadowPass(GraphicsShadowCascades cascades)
    {
        ValidateRecording();
        _owner.BeginDirectionalShadowPass(cascades);
        _owner.TapeOwnerTargets(PostFrameTapeOwnerPostcondition.ShadowTargets);
        _owner.RecordWorldShadowFrame(cascades);
        InvalidatePipelineBindings();
    }

    public void SelectShadowCascade(int cascade)
    {
        ValidateRecording();
        _owner.SelectShadowCascade(cascade);
        _owner.TapeShadowCascade(cascade);
    }

    public bool CanKeepShadows => _owner.CanKeepShadows;
    public int KeptShadowGeneration => _owner.KeptShadowGeneration;
    public void RenewKeptShadow(int cascade) { ValidateRecording(); _owner.RenewKeptShadow(cascade); }
    public void UseKeptShadows(uint cascades) { ValidateRecording(); _owner.UseKeptShadows(cascades); }

    public void SetLocalLights(GraphicsLocalLightFrame frame)
    {
        ValidateRecording();
        ArgumentNullException.ThrowIfNull(frame);
        _owner.SetLocalLights(this, frame);
    }

    public bool ReceivesClouds => _owner.DirectionalShadows.Enabled;
    public void SetClouds(in GraphicsCloudFrame clouds) => _owner.SetClouds(clouds);
    public bool LightsAir => _owner.LightsAir;

    public void LightAir(GraphicsAirFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        _owner.LightAir(this, frame);
    }

    public void EndDirectionalShadowPass()
    {
        ValidateRecording();
        _owner.EndDirectionalShadowPass();
        _owner.TapeOwnerTargets(PostFrameTapeOwnerPostcondition.ShadowReturnTargets);
        _owner.WorldBindingRecorder?.Viewport(0,0,_owner.WorldWidth,_owner.WorldHeight);
        _owner.WorldBindingRecorder?.Scissor(0,0,_owner.WorldWidth,_owner.WorldHeight);
        InvalidatePipelineBindings();
    }

    public void MarkTiming(GraphicsTimingPass pass)
    {
        ValidateRecording();
        _owner.MarkTiming(pass);
    }

    public void BeginPass(GraphicsFramePass pass)
    {
        ValidateRecording();
        if (_owner.BeginPass(pass, this))
        {
            if (_owner.ActivePostFrameTape is { } tape)
            {
                tape.Pass(_owner.ActivePostFrameTapeInvocation, PostFrameTapePass.Composition, false);
                tape.Pass(_owner.ActivePostFrameTapeInvocation, PostFrameTapePass.Overlay, true);
            }
            InvalidatePipelineBindings();
        }
    }

    public void SetViewport(float x, float y, float width, float height)
    {
        ValidateRecording();
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                "Viewport dimensions must be positive.");
        }

        var tape = _owner.ActivePostFrameTape;
        tape?.ViewportRequest(_owner.ActivePostFrameTapeInvocation, BitConverter.SingleToUInt32Bits(x), BitConverter.SingleToUInt32Bits(y),
            BitConverter.SingleToUInt32Bits(width), BitConverter.SingleToUInt32Bits(height), 0, BitConverter.SingleToUInt32Bits(1));
        try { _commandList.RSSetViewport(new Viewport(x, y, width, height)); }
        catch when (tape is not null) { tape.NativeFailed(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.Viewport, 0); throw; }
        if (tape is not null)
            tape.Viewport(_owner.ActivePostFrameTapeInvocation, BitConverter.SingleToUInt32Bits(x), BitConverter.SingleToUInt32Bits(y),
                BitConverter.SingleToUInt32Bits(width), BitConverter.SingleToUInt32Bits(height), 0, BitConverter.SingleToUInt32Bits(1));
        _owner.WorldBindingRecorder?.Viewport(x,y,width,height);
    }

    public void SetScissor(int left, int top, int right, int bottom)
    {
        ValidateRecording();
        if (right <= left || bottom <= top)
        {
            throw new ArgumentOutOfRangeException(
                nameof(right),
                "Scissor bounds must describe a positive area.");
        }

        RectI rectangle = RectI.FromLTRB(left, top, right, bottom);
        var tape = _owner.ActivePostFrameTape;
        tape?.Request(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.Scissor, 0, 0,
            unchecked((uint)left), unchecked((uint)top), unchecked((uint)right), unchecked((uint)bottom));
        try { _commandList.RSSetScissorRect(rectangle); }
        catch when (tape is not null) { tape.NativeFailed(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.Scissor, 0); throw; }
        if (tape is not null)
            tape.NativeReturned(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.Scissor, 0, 0,
                unchecked((uint)left), unchecked((uint)top), unchecked((uint)right), unchecked((uint)bottom));
        _owner.WorldBindingRecorder?.Scissor(left,top,right,bottom);
    }

    public void SetPipeline(IGraphicsPipeline pipeline)
    {
        ValidateRecording();
        ArgumentNullException.ThrowIfNull(pipeline);
        if (pipeline.Description.TargetFormat != _owner.ActiveTargetFormat)
            throw new ArgumentException("Pipeline output format does not match the active frame pass.", nameof(pipeline));

        if (pipeline is not D3D12GraphicsPipeline d3d12Pipeline ||
            !ReferenceEquals(d3d12Pipeline.Owner, _owner))
        {
            throw new ArgumentException(
                "The graphics pipeline was not created by this graphics device.",
                nameof(pipeline));
        }

        _owner.UseResource(d3d12Pipeline.Lifetime);
        var tape = _owner.ActivePostFrameTape;
        uint pipelineIdentity = tape is null ? 0 : _owner.TapePipelineIdentity(d3d12Pipeline);
        if (tape is not null) tape.Request(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.Pipeline, 0, pipelineIdentity);
        if (ReferenceEquals(_pipeline, d3d12Pipeline))
        {
            tape?.CacheHit(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.Pipeline, 0);
            _owner.ValidateParticlePipeline(d3d12Pipeline);
            _owner.RecordWorldPipeline(d3d12Pipeline,false);
            return;
        }
        _heapBound = false;
        _owner.InvalidateTextureBindings();
        _pipeline = d3d12Pipeline;
        _computePipeline = null;
        uint rootIdentity = tape is null ? 0 : _owner.TapePipelineIdentity(d3d12Pipeline, root: true);
        tape?.Request(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.RootSignature, 0, rootIdentity);
        try { _commandList.SetGraphicsRootSignature(d3d12Pipeline.RootSignature); }
        catch when (tape is not null) { tape.NativeFailed(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.RootSignature, 0); throw; }
        if (tape is not null)
        {
            tape.InvalidateRoot(_owner.ActivePostFrameTapeInvocation);
            tape.NativeReturned(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.RootSignature, 0, rootIdentity);
        }
        try { _commandList.SetPipelineState(d3d12Pipeline.PipelineState); }
        catch when (tape is not null) { tape.NativeFailed(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.Pipeline, 0); throw; }
        tape?.NativeReturned(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.Pipeline, 0, pipelineIdentity);
        if (pipeline.Description.DirectionalShadowReceiver) _owner.BindDirectionalShadowReceiver(d3d12Pipeline);
        if (pipeline.Description.DirectionalShadowReceiver) _owner.TapeShadowReceiver(d3d12Pipeline);
        if (pipeline.Description.MaterialTable) _owner.BindMaterialTable(d3d12Pipeline);
        _owner.ValidateParticlePipeline(d3d12Pipeline);
        if (pipeline.Description.LocalLightReceiver) _owner.BindLocalLights(d3d12Pipeline);
        _owner.RecordWorldPipeline(d3d12Pipeline,true);
        PrimitiveTopology topology = d3d12Pipeline.Description.PrimitiveTopology switch
            {
                GraphicsPrimitiveTopology.TriangleList =>
                    PrimitiveTopology.TriangleList,
                GraphicsPrimitiveTopology.LineList =>
                    PrimitiveTopology.LineList,
                _ => throw new ArgumentOutOfRangeException(
                    nameof(pipeline),
                    d3d12Pipeline.Description.PrimitiveTopology,
                    "Unsupported graphics primitive topology.")
            };
        tape?.Request(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.Topology, 0, (ulong)topology);
        try { _commandList.IASetPrimitiveTopology(topology); }
        catch when (tape is not null) { tape.NativeFailed(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.Topology, 0); throw; }
        if (tape is not null)
            tape.NativeReturned(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.Topology, 0, (ulong)topology);
    }

    public void SetVertexBuffer(
        IGraphicsBuffer buffer,
        int strideInBytes,
        int offsetInBytes = 0,
        int inputSlot = 0)
    {
        D3D12GraphicsBuffer d3d12Buffer = ValidateBuffer(buffer);

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(strideInBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(inputSlot);

        ulong remaining = ValidateBufferOffset(d3d12Buffer, offsetInBytes);
        RememberInput(inputSlot, d3d12Buffer);
        var view = new VertexBufferView(
            d3d12Buffer.Resource.GPUVirtualAddress + (ulong)offsetInBytes,
            checked((uint)remaining),
            checked((uint)strideInBytes));

        var tape = _owner.ActivePostFrameTape;
        uint tapeIdentity = tape is null ? 0 : _owner.TapeBufferIdentity(d3d12Buffer);
        tape?.Request(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.VertexBuffer, (uint)inputSlot,
            tapeIdentity, (uint)offsetInBytes, remaining, (uint)strideInBytes);
        try { _commandList.IASetVertexBuffers(checked((uint)inputSlot), view); }
        catch when (tape is not null) { tape.NativeFailed(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.VertexBuffer, (uint)inputSlot); throw; }
        if (tape is not null)
            tape.NativeReturned(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.VertexBuffer, (uint)inputSlot,
                tapeIdentity, (uint)offsetInBytes, remaining, (uint)strideInBytes);
        if (_owner.WorldBindingRecorder is { } journal)
        {
            ulong identity = journal.Define(d3d12Buffer.Lifetime, "buffer", buffer: d3d12Buffer.Description);
            journal.Vertex(identity, inputSlot, strideInBytes, offsetInBytes, remaining);
            _owner.BoundInputTracker?.BindBuffer(d3d12Buffer.Lifetime, identity, false, inputSlot, checked((ulong)offsetInBytes), remaining);
        }
    }

    public void SetIndexBuffer(
        IGraphicsBuffer buffer,
        GraphicsIndexFormat format,
        int offsetInBytes = 0)
    {
        D3D12GraphicsBuffer d3d12Buffer = ValidateBuffer(buffer);
        ulong remaining = ValidateBufferOffset(d3d12Buffer, offsetInBytes);
        RememberInput(VertexSlots, d3d12Buffer);

        Format nativeFormat = format switch
        {
            GraphicsIndexFormat.SixteenBit => Format.R16_UInt,
            GraphicsIndexFormat.ThirtyTwoBit => Format.R32_UInt,
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };

        var tape = _owner.ActivePostFrameTape;
        uint tapeIdentity = tape is null ? 0 : _owner.TapeBufferIdentity(d3d12Buffer);
        tape?.Request(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.IndexBuffer, 0,
            tapeIdentity, (uint)offsetInBytes, remaining, format == GraphicsIndexFormat.SixteenBit ? 2UL : 4UL);
        try { _commandList.IASetIndexBuffer(d3d12Buffer.Resource.GPUVirtualAddress + (ulong)offsetInBytes, checked((uint)remaining), nativeFormat); }
        catch when (tape is not null) { tape.NativeFailed(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.IndexBuffer, 0); throw; }
        if (tape is not null)
            tape.NativeReturned(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.IndexBuffer, 0,
                tapeIdentity, (uint)offsetInBytes, remaining, format == GraphicsIndexFormat.SixteenBit ? 2UL : 4UL);
        if (_owner.WorldBindingRecorder is { } journal)
        {
            ulong identity = journal.Define(d3d12Buffer.Lifetime, "buffer", buffer: d3d12Buffer.Description);
            journal.Index(identity, format, offsetInBytes, remaining);
            _owner.BoundInputTracker?.BindBuffer(d3d12Buffer.Lifetime, identity, true, 0, checked((ulong)offsetInBytes), remaining);
        }
    }

    public void SetVertexShaderBuffer(IGraphicsBuffer buffer, int offsetInBytes = 0)
    {
        D3D12GraphicsBuffer native = ValidateBuffer(buffer);
        if (_pipeline is not { Description.VertexShaderBuffer: true })
            throw new InvalidOperationException("The current graphics pipeline does not declare a buffer for its vertex shader.");
        if (native.Description.Memory == GraphicsBufferMemory.Readback)
            throw new ArgumentException("A shader cannot read a readback buffer.", nameof(buffer));
        if (offsetInBytes % 4 != 0) throw new ArgumentOutOfRangeException(nameof(offsetInBytes), "Shader buffers start at a multiple of four bytes.");
        ValidateBufferOffset(native, offsetInBytes);
        RememberInput(ShaderBufferSlot, native);
        // The runtime may read the data as soon as it is bound, so a fresh copy must be readable before that.
        native.UseForReading(_commandList);
        _commandList.SetGraphicsRootShaderResourceView(checked((uint)D3D12GraphicsDevice.VertexShaderBufferRoot(_pipeline.Description)),
            native.Resource.GPUVirtualAddress + (ulong)offsetInBytes);
    }

    public void SetVertexConstants(ReadOnlySpan<float> values)
    {
        ValidateRecording();
        if (_pipeline is null)
        {
            throw new InvalidOperationException(
                "A graphics pipeline must be bound before setting root constants.");
        }

        int expectedCount = _pipeline.Description.VertexRootConstantCount;
        if (expectedCount == 0)
        {
            throw new InvalidOperationException(
                "The current graphics pipeline does not declare vertex root constants.");
        }

        if (values.Length != expectedCount)
        {
            throw new ArgumentException(
                $"The current graphics pipeline expects {expectedCount} vertex constants.",
                nameof(values));
        }

        if (_owner.BoundInputTracker is not null || _owner.ActivePostFrameTape is not null)
        {
            if (values.Length > 64) throw new InvalidOperationException("Bound constants exceed64words.");
            Span<float> frozen = stackalloc float[64];
            values.CopyTo(frozen);
            SetVertexConstantsCore(frozen[..values.Length]);
        }
        else SetVertexConstantsCore(values);
    }

    private void SetVertexConstantsCore(ReadOnlySpan<float> values)
    {
        _owner.RecordCaptureInput(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values));
        _owner.TapeVertexConstantsRequest(values.Length, _pipeline!.Description.VertexConstantsInBuffer);
        try
        {
            if (_pipeline.Description.VertexConstantsInBuffer) _owner.SetBufferedVertexConstants(values);
            else _commandList.SetGraphicsRoot32BitConstants(0, values);
        }
        catch when (_owner.ActivePostFrameTape is { })
        {
            _owner.ActivePostFrameTape!.NativeFailed(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.RootParameter, 0);
            throw;
        }
        _owner.RecordWorldConstants(values, _pipeline.Description.VertexConstantsInBuffer);
        _owner.TapeVertexConstants(values, _pipeline.Description.VertexConstantsInBuffer);
    }

    public void SetPixelTexture(
        int slot,
        IGraphicsTexture texture)
    {
        ValidateRecording();
        if (_pipeline is null)
        {
            _owner.RecordTextureBindingFailure();
            throw new InvalidOperationException(
                "A graphics pipeline must be bound before setting pixel textures.");
        }

        if (slot < 0 ||
            slot >= _pipeline.Description.PixelTextureCount)
        {
            _owner.RecordTextureBindingFailure();
            throw new ArgumentOutOfRangeException(
                nameof(slot),
                slot,
                $"The current graphics pipeline declares {_pipeline.Description.PixelTextureCount} pixel textures.");
        }

        ArgumentNullException.ThrowIfNull(texture);

        if (texture is not D3D12GraphicsTexture d3d12Texture ||
            !ReferenceEquals(d3d12Texture.Owner, _owner))
        {
            _owner.RecordTextureBindingFailure();
            throw new ArgumentException(
                "The graphics texture was not created by this graphics device.",
                nameof(texture));
        }

        if (d3d12Texture.IsDisposed)
        {
            _owner.RecordTextureBindingFailure();
            throw new ObjectDisposedException(
                nameof(texture),
                "Disposed graphics textures cannot be rebound.");
        }

        _owner.UseResource(d3d12Texture.Lifetime);
        bool cached=_owner.TextureBindingMatches(slot,d3d12Texture);
        var tape = _owner.ActivePostFrameTape;
        uint textureIdentity = tape is null ? 0 : _owner.TapeTextureIdentity(d3d12Texture);
        tape?.Request(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.TextureTable, (uint)slot, textureIdentity,
            (ulong)d3d12Texture.DescriptorIndex, (uint)((_pipeline.Description.VertexRootConstantCount > 0 ? 1 : 0) + slot),
            tape is null ? 0 : _owner.TapeShaderHeapIdentity(), (uint)d3d12Texture.Description.Format | ((ulong)(uint)d3d12Texture.Description.ColorSpace << 8));
        if (_owner.WorldBindingRecorder is { } journal)
        {
            ulong identity = journal.Define(d3d12Texture.Lifetime, "texture", texture: d3d12Texture.Description, descriptor: d3d12Texture.DescriptorIndex);
            journal.Texture(identity, slot, !cached);
            _owner.BoundInputTracker?.BindTexture(d3d12Texture.Lifetime, identity, slot);
        }
        if (cached)
        {
            tape?.CacheHit(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.TextureTable, (uint)slot);
            return;
        }
        if (!_heapBound)
        {
            try { _commandList.SetDescriptorHeaps(_owner.ShaderResourceHeap); }
            catch when (tape is not null) { tape.NativeFailed(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.DescriptorHeap, 0); throw; }
            _owner.TapeDescriptorHeapReturned();
            _heapBound = true;
        }

        int rootParameterIndex =
            (_pipeline.Description.VertexRootConstantCount > 0 ? 1 : 0) +
            slot;

        try { _commandList.SetGraphicsRootDescriptorTable(checked((uint)rootParameterIndex), d3d12Texture.GpuDescriptorHandle); }
        catch when (tape is not null) { tape.NativeFailed(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.TextureTable, (uint)slot); throw; }
        tape?.NativeReturned(_owner.ActivePostFrameTapeInvocation, PostFrameTapeBinding.TextureTable, (uint)slot, textureIdentity,
            (ulong)d3d12Texture.DescriptorIndex, (uint)rootParameterIndex, tape is null ? 0 : _owner.TapeShaderHeapIdentity(),
            (uint)d3d12Texture.Description.Format | ((ulong)(uint)d3d12Texture.Description.ColorSpace << 8));
        _owner.RememberTextureBinding(slot, d3d12Texture);
    }

    public void Draw(int vertexCount, int startVertex = 0) => DrawCore(vertexCount, startVertex, sceneBackground: false);

    internal void DrawSceneBackground() => DrawCore(3, 0, sceneBackground: true);

    private void DrawCore(int vertexCount, int startVertex, bool sceneBackground)
    {
        ValidateRecording();
        if (vertexCount <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(vertexCount),
                vertexCount,
                "Draw calls must contain at least one vertex.");
        }

        if (startVertex < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(startVertex),
                startVertex,
                "The start vertex cannot be negative.");
        }

        if (sceneBackground) _owner.RecordSceneBackgroundDraw(_pipeline);
        else _owner.RecordDirectionalShadowDraw(1);
        if (!sceneBackground && _owner.WorldBindingRecorder is { } journal && _owner.OpaqueWorldBindingPass)
        {
            journal.Draw(false, vertexCount, 1, startVertex, 0, 0);
            _owner.BoundInputTracker?.Draw(journal.RecordedDrawCount - 1);
        }
        PrepareWritableInputs();
        _commandList.DrawInstanced(
            checked((uint)vertexCount),
            1,
            checked((uint)startVertex),
            0);
        if (_owner.ActivePostFrameTape is { } tape)
            tape.Draw(_owner.ActivePostFrameTapeInvocation, false, vertexCount, 1, startVertex, 0, 0);
    }

    public void DrawIndexed(
        int indexCount,
        int startIndex = 0,
        int baseVertex = 0) =>
        DrawIndexedInstanced(
            indexCount,
            1,
            startIndex,
            baseVertex);

    public void DrawIndexedInstanced(
        int indexCount,
        int instanceCount,
        int startIndex = 0,
        int baseVertex = 0,
        int startInstance = 0)
    {
        ValidateRecording();
        if (indexCount <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(indexCount),
                indexCount,
                "Indexed draw calls must contain at least one index.");
        }

        if (instanceCount <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(instanceCount),
                instanceCount,
                "Instanced draw calls must contain at least one instance.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(startIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(startInstance);

        _owner.RecordDirectionalShadowDraw(instanceCount);
        if (_owner.WorldBindingRecorder is { } journal && _owner.OpaqueWorldBindingPass)
        {
            journal.Draw(true, indexCount, instanceCount, startIndex, baseVertex, startInstance);
            _owner.BoundInputTracker?.Draw(journal.RecordedDrawCount - 1);
        }
        PrepareWritableInputs();
        _commandList.DrawIndexedInstanced(
            checked((uint)indexCount),
            checked((uint)instanceCount),
            checked((uint)startIndex),
            baseVertex,
            checked((uint)startInstance));
        if (_owner.ActivePostFrameTape is { } tape)
            tape.Draw(_owner.ActivePostFrameTapeInvocation, true, indexCount, instanceCount, startIndex, baseVertex, startInstance);
    }

    private D3D12GraphicsBuffer ValidateBuffer(IGraphicsBuffer buffer)
    {
        ValidateRecording();
        ArgumentNullException.ThrowIfNull(buffer);

        if (buffer is not D3D12GraphicsBuffer d3d12Buffer ||
            !ReferenceEquals(d3d12Buffer.Owner, _owner))
        {
            throw new ArgumentException(
                "The graphics buffer was not created by this graphics device.",
                nameof(buffer));
        }

        _owner.UseResource(d3d12Buffer.Lifetime);
        return d3d12Buffer;
    }

    private static ulong ValidateBufferOffset(
        D3D12GraphicsBuffer buffer,
        int offsetInBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offsetInBytes);

        ulong offset = (ulong)offsetInBytes;
        if (offset >= buffer.Description.SizeInBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(offsetInBytes));
        }

        return buffer.Description.SizeInBytes - offset;
    }
}
