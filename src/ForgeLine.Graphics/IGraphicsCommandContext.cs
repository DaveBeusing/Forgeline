namespace ForgeLine.Graphics;

public interface IGraphicsCommandContext
{
    void BeginParticlePass() => throw new NotSupportedException();
    /// <summary>With reflections the submission starts with a small copy of the scene for pipelines that mirror it.</summary>
    void BeginParticlePass(bool reflects) => BeginParticlePass();
    void EndParticlePass() => throw new NotSupportedException();
    /// <summary>
    /// Inside a particle submission: what follows is drawn at half resolution until <see cref="EndSmoke"/> lays it over the
    /// scene. False if this frame has no such layer. Pipelines and their inputs have to be set again after both calls.
    /// </summary>
    bool BeginSmoke() => false;
    /// <param name="depthRange">Holds -M33 and M43 of the projection.</param>
    void EndSmoke(System.Numerics.Vector2 depthRange) => throw new NotSupportedException();
    void SetAtmosphereView(GraphicsAtmosphereView view) => throw new NotSupportedException();
    // Precedes all world draws. Without a call the frame has no ambient occlusion.
    /// <summary>Starts temporal antialiasing for this frame. Only valid if the device has it enabled.</summary>
    void SetTemporalView(GraphicsTemporalView view) => throw new NotSupportedException();
    /// <summary>
    /// Between these calls renderers draw their moving objects again and write how far each point went on the screen, in
    /// shares of the picture. Returns null if there is no earlier picture to compare with.
    /// </summary>
    GraphicsMotionCamera? BeginMotionPass() => null;
    void EndMotionPass() => throw new NotSupportedException();
    void SetAmbientOcclusionView(GraphicsAmbientOcclusionView view) => throw new NotSupportedException();
    int Width { get; }

    int Height { get; }

    int FrameIndex { get; }

    // Starts with the first shadow view selected.
    void BeginDirectionalShadowPass(GraphicsShadowCascades cascades) => throw new NotSupportedException();
    void SelectShadowCascade(int cascade) => throw new NotSupportedException();
    void EndDirectionalShadowPass() => throw new NotSupportedException();

    /// <summary>True if shadows of earlier frames can be used again.</summary>
    bool CanKeepShadows => false;
    /// <summary>Another number means that all kept shadows are lost.</summary>
    int KeptShadowGeneration => 0;
    // These follow the start of the shadow pass. The draws after the first call replace what is kept of one view.
    // The second call ends that, puts the kept shadows of the named views into the map and selects its first view.
    void RenewKeptShadow(int cascade) => throw new NotSupportedException();
    void UseKeptShadows(uint cascades) => throw new NotSupportedException();
    // Follows the shadow pass and precedes all world draws. Without a call the frame has no local lights.
    void SetLocalLights(GraphicsLocalLightFrame frame) => throw new NotSupportedException();

    /// <summary>True if this frame has shadows that clouds can add to.</summary>
    bool ReceivesClouds => false;
    // Follows the shadow pass and precedes lit air and all world draws. Without a call the sky is open.
    void SetClouds(in GraphicsCloudFrame clouds) => throw new NotSupportedException();

    /// <summary>True if this frame can show light in the air.</summary>
    bool LightsAir => false;
    // Follows the local lights and precedes all world draws. Without a call the frame only has the plain haze.
    void LightAir(GraphicsAirFrame frame) => throw new NotSupportedException();

    // Markers preserve the direct-output submission path. World precedes Overlay;
    // repeating the current marker is harmless. Native contexts validate ordering.
    void BeginPass(GraphicsFramePass pass) { }

    // Starts the graphics time of one part of the frame and ends the part before it. It never changes what is drawn.
    void MarkTiming(GraphicsTimingPass pass) { }

    void SetViewport(float x, float y, float width, float height);

    void SetScissor(int left, int top, int right, int bottom);

    void SetPipeline(IGraphicsPipeline pipeline);

    void SetVertexBuffer(
        IGraphicsBuffer buffer,
        int strideInBytes,
        int offsetInBytes = 0,
        int inputSlot = 0);

    void SetIndexBuffer(
        IGraphicsBuffer buffer,
        GraphicsIndexFormat format,
        int offsetInBytes = 0);

    void SetVertexConstants(ReadOnlySpan<float> values);

    // For pipelines with VertexShaderBuffer. It lasts until the next pipeline.
    void SetVertexShaderBuffer(IGraphicsBuffer buffer, int offsetInBytes = 0) =>
        throw new NotSupportedException("This graphics command context does not support buffers for vertex shaders.");

    void SetPixelTexture(
        int slot,
        IGraphicsTexture texture) =>
        throw new NotSupportedException(
            "This graphics command context does not support texture binding.");

    void SetPixelTexture(int slot, IGraphicsWritableTexture texture) =>
        throw new NotSupportedException("This graphics command context does not support writable textures.");

    void Draw(int vertexCount, int startVertex = 0);

    void DrawIndexed(
        int indexCount,
        int startIndex = 0,
        int baseVertex = 0);

    void DrawIndexedInstanced(
        int indexCount,
        int instanceCount,
        int startIndex = 0,
        int baseVertex = 0,
        int startInstance = 0);

    // Draws up to maximumDraws entries of GraphicsDrawArguments or GraphicsDrawIndexedArguments. With a count buffer,
    // its 32-bit value lowers the number; zero draws nothing. The pipeline and buffers are the ones bound for ordinary draws.
    void DrawIndirect(IGraphicsBuffer arguments, int maximumDraws = 1, int offsetInBytes = 0,
        IGraphicsBuffer? count = null, int countOffsetInBytes = 0) => throw ComputeUnsupported();
    void DrawIndexedIndirect(IGraphicsBuffer arguments, int maximumDraws = 1, int offsetInBytes = 0,
        IGraphicsBuffer? count = null, int countOffsetInBytes = 0) => throw ComputeUnsupported();

    // Compute work runs between the draws, in the order of the calls. The context waits where one step reads or writes
    // what an earlier step wrote. Setting a compute pipeline ends the graphics pipeline, its constants and textures, and the
    // other way round. Bindings of a compute pipeline last until the next pipeline.
    /// <summary>
    /// False while a capture or its evidence records the frame. It wants to see every value in the frame that uses it, so
    /// the frame must neither compute anything nor rely on what earlier frames have left in writable buffers.
    /// </summary>
    bool MayUseEarlierFrames => false;

    void SetComputePipeline(IGraphicsComputePipeline pipeline) => throw ComputeUnsupported();
    void SetComputeConstants(ReadOnlySpan<uint> values) => throw ComputeUnsupported();
    void SetComputeBuffer(int slot, IGraphicsBuffer buffer, int offsetInBytes = 0) => throw ComputeUnsupported();
    void SetComputeWritableBuffer(int slot, IGraphicsBuffer buffer, int offsetInBytes = 0) => throw ComputeUnsupported();
    void SetComputeTexture(int slot, IGraphicsTexture texture) => throw ComputeUnsupported();
    // Without a mip the shader can read all of them.
    void SetComputeTexture(int slot, IGraphicsWritableTexture texture, int? mip = null) => throw ComputeUnsupported();
    void SetComputeWritableTexture(int slot, IGraphicsWritableTexture texture, int mip = 0) => throw ComputeUnsupported();
    void Dispatch(int groupsX, int groupsY = 1, int groupsZ = 1) => throw ComputeUnsupported();
    void DispatchIndirect(IGraphicsBuffer arguments, int offsetInBytes = 0) => throw ComputeUnsupported();

    /// <summary>True if <see cref="BeginSceneDepthReading"/> can be used while the world is drawn.</summary>
    bool CanReadSceneDepth => false;
    /// <summary>Size of the depth picture of the world.</summary>
    (int Width, int Height) SceneDepthSize => (0, 0);
    /// <summary>The size that <see cref="SceneDepthSize"/> can reach in later frames without new settings.</summary>
    (int Width, int Height) LargestSceneDepthSize => SceneDepthSize;
    // Between these calls compute steps can read the depth of what the world has drawn so far, and nothing can be drawn.
    void BeginSceneDepthReading() => throw ComputeUnsupported();
    void EndSceneDepthReading() => throw ComputeUnsupported();
    void SetComputeSceneDepth(int slot) => throw ComputeUnsupported();

    // Sets every 32-bit value of a writable buffer.
    void ClearBuffer(IGraphicsBuffer buffer, uint value = 0) => throw ComputeUnsupported();
    // The target is a writable or a readback buffer.
    void CopyBuffer(IGraphicsBuffer source, IGraphicsBuffer target, int sizeInBytes, int sourceOffsetInBytes = 0, int targetOffsetInBytes = 0) =>
        throw ComputeUnsupported();
    // The description of the texture tells the row pitch and size. The offset must be a multiple of 512.
    void CopyTexture(IGraphicsWritableTexture source, int mip, IGraphicsBuffer target, int targetOffsetInBytes = 0) => throw ComputeUnsupported();

    private static NotSupportedException ComputeUnsupported() => new("This graphics command context does not support compute work.");
}
