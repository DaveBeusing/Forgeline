using ForgeLine.Graphics.RenderContracts;

namespace ForgeLine.Graphics;

public interface IGraphicsDevice : IGraphicsPipelineFactory, IDisposable
{
    bool IsRecording => false;
    bool SupportsUiText => false;
    ulong? AvailableMemoryBudgetBytes => null;
    /// <summary>
    /// What can still be uploaded before the next frame without disturbing it. It is also zero when creating meshes and
    /// textures already took long enough or earlier copies are still running. Loading that can wait stops at zero and goes on after the next frame.
    /// Meshes and textures that the frame needs are accepted at any time.
    /// </summary>
    long UploadBytesLeft => long.MaxValue;
    GraphicsPresentationSettings Presentation => new(VerticalSync: true, LowDelay: false);
    void ConfigurePresentation(GraphicsPresentationSettings settings) { }

    /// <summary>The display with the window, as of the latest frame.</summary>
    GraphicsDisplay Display => default;

    /// <summary>Shows the picture for setting the brightest light, or removes it. Only a wide range shows it.</summary>
    void ShowHdrCalibration(GraphicsHdrCalibration? place) { }
    /// <summary>Waits until the display is ready for another picture. Read input and camera after this call.</summary>
    void WaitForPresentation() { }
    /// <summary>Time spent in <see cref="WaitForPresentation"/> for the last presented frame.</summary>
    double PresentationWaitMilliseconds => 0;
    bool SupportsPostProcessing => false;
    bool SupportsAtmosphere => false;
    bool SupportsDirectionalShadows => false;
    /// <summary>What <see cref="IGraphicsCommandContext.MayUseEarlierFrames"/> will say in the next frame, as far as it is known.</summary>
    bool MayUseEarlierFrames => false;
    bool ParticleDepthEnabled => false;
    GraphicsPostProcessingSettings PostProcessing => GraphicsPostProcessingSettings.Neutral;
    void ConfigurePostProcessing(GraphicsPostProcessingSettings settings)
    {
        settings.Validate();
        if (settings != GraphicsPostProcessingSettings.Neutral) throw new NotSupportedException("Postprocessing is unsupported.");
    }
    /// <summary>
    /// Sets the size of the world relative to the window for the next frames. It needs <see cref="GraphicsSceneOutputSettings.VariableScale"/>
    /// and temporal antialiasing, creates nothing and keeps the earlier pictures.
    /// </summary>
    void SetWorldScale(float scale) => throw new NotSupportedException("The size of the world cannot change between frames.");
    /// <summary>Size of the world in the next frame relative to the window.</summary>
    float WorldScale => SceneOutput.ResolutionScale;
    bool SupportsParticleRendering => false;
    void ConfigureParticleDepth(bool enabled) { if (enabled) throw new NotSupportedException("Depth-aware particles are unsupported."); }
    /// <summary>Needs linear scene output. Readers of the scene depth can then also read the colors of the scene behind them.</summary>
    void ConfigureSceneReflections(bool enabled) { if (enabled) throw new NotSupportedException("Reflections of the scene are unsupported."); }
    void ConfigureAtmosphere(GraphicsAtmosphereSettings settings)
    {
        settings.Validate();
        if (settings.Enabled) throw new NotSupportedException("Atmospheric depth composition is unsupported by this graphics device.");
    }
    void ConfigureDirectionalShadows(GraphicsDirectionalShadowSettings settings)
    {
        settings.Validate();
        if (settings.Enabled) throw new NotSupportedException("Directional shadows are unsupported by this graphics device.");
    }
    // Ambient occlusion needs linear scene output.
    bool SupportsAmbientOcclusion => false;
    void ConfigureAmbientOcclusion(GraphicsAmbientOcclusionSettings settings)
    {
        settings.Validate();
        if (settings.Enabled) throw new NotSupportedException("Ambient occlusion is unsupported by this graphics device.");
    }
    // Local lights also need directional shadows to be configured first.
    bool SupportsLocalLights => false;
    void ConfigureLocalLights(GraphicsLocalLightSettings settings)
    {
        settings.Validate();
        if (settings.Enabled) throw new NotSupportedException("Local lights are unsupported by this graphics device.");
    }
    // The device and its resources have one creating-thread owner. Command contexts
    // are valid only inside RenderFrame's callback. A frame index is reusable only
    // after its previous GPU submission completes. Resource disposal invalidates
    // the wrapper immediately; native release follows its final GPU use.
    GraphicsDiagnostics Diagnostics { get; }


    void ConfigureSceneOutput(GraphicsSceneOutputSettings settings)
    {
        settings.Validate();
        if (settings.Enabled)
            throw new NotSupportedException("This graphics device does not support linear scene composition.");
    }

    // Advances only after a non-occluded successful swap-chain presentation.
    ulong PresentedFrameCount => Diagnostics.Surface.PresentedFrameCount;

    /// <summary>
    /// Starts to create pipelines on other threads. Creating one of them later takes the prepared one. A device that
    /// cannot prepare ignores the call.
    /// </summary>
    void PreparePipelines(IReadOnlyList<GraphicsPipelineDescription> descriptions) { }

    IGraphicsBuffer CreateBuffer(GraphicsBufferDescription description);

    // Upload-heap compatibility implementation. Input is consumed before return, on
    // this device's owner. The same queue stream can bind it immediately. Disposing
    // invalidates its wrapper; existing last-use fence retirement releases native data.
    IGraphicsBuffer CreateInitializedStaticBuffer(InitializedStaticBufferDescription description, ReadOnlySpan<byte> initialData)
    {
        description.Validate(initialData.Length);
        IGraphicsBuffer buffer = CreateBuffer(new(description.SizeInBytes, GraphicsBufferMemory.Upload));
        try { buffer.SetData(initialData); return buffer; }
        catch { buffer.Dispose(); throw; }
    }


    IGraphicsTexture CreateTexture(
        GraphicsTextureData texture) =>
        throw new NotSupportedException(
            "This graphics device does not support textures.");

    /// <summary>Adds a material to the table that every pipeline with <see cref="GraphicsPipelineDescription.MaterialTable"/> reads.</summary>
    IGraphicsMaterial CreateMaterial(GraphicsMaterialDescription description) => new DetachedGraphicsMaterial(description);

    IGraphicsWritableTexture CreateWritableTexture(GraphicsWritableTextureDescription description) =>
        throw new NotSupportedException("This graphics device does not support writable textures.");

    void RenderFrame(
        GraphicsColor clearColor,
        Action<IGraphicsCommandContext>? recordCommands = null);

    /// <summary>Keeps the driver from exchanging shaders for better ones in the background, which can round the last bit of a
    /// color differently. Waits until all exchanges that are under way are done. False if that takes too long, or if the driver or
    /// the system does not allow it. Windows asks for its developer mode.</summary>
    bool HoldShaders(bool hold) => false;

    // Explicit qualification readback on the creating thread; never part of ordinary frames.
    byte[] CaptureFrame(GraphicsColor clearColor, Action<IGraphicsCommandContext> recordCommands, bool captureShadowDepth = false) =>
        throw new NotSupportedException("Native frame capture is unsupported.");
    IReadOnlyList<GraphicsStageFootprint> CaptureStageFootprints(GraphicsCaptureStages stages = GraphicsCaptureStages.All) =>
        throw new NotSupportedException("Native stage footprint inspection is unsupported.");
    // Additive opt-in stage readback; old implementations and CaptureFrame callers are unchanged.
    GraphicsStageCapture CaptureFrameDiagnostics(GraphicsColor clearColor, Action<IGraphicsCommandContext> recordCommands,
        GraphicsCaptureStages stages = GraphicsCaptureStages.All) =>
        throw new NotSupportedException("Native stage capture is unsupported.");
    string? CaptureInputFingerprint => null;
    ReadOnlyMemory<byte> CaptureShadowDepth => ReadOnlyMemory<byte>.Empty;

    void Resize(int width, int height);

    void WaitForIdle();
}
