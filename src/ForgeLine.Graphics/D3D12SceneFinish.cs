using System.Runtime.InteropServices;
using Vortice.Direct3D;

namespace ForgeLine.Graphics;

/// <summary>
/// Finishes the picture in several steps instead of one. Frames that record evidence keep to the single pass that the
/// evidence describes, see <see cref="ComposeScene"/>.
/// </summary>
internal sealed partial class D3D12GraphicsDevice
{
    private const int GroupSize = 8, MostGlowSizes = 7;
    // Where brightness starts to glow, the brightest single pixel, and the most light that glow adds. White of the display is about three.
    private const float GlowKnee = 1.6f, GlowBrightest = 12, GlowLimit = .8f, WiderGlow = .62f;
    private const float AdaptationSeconds = 1.5f;
    private const int BrightnessColumns = 128, BrightnessRows = 72;
    private FinishResources? _finish;
    private FinishSteps? _finishSteps;
    private (GraphicsPostProcessingSettings Settings, bool Aces)? _tableContent;
    private bool _forgetsBrightness;
    private long _brightnessMeasured;

    private bool FinishesInSteps => _sceneOutput.Enabled && (_postProcessing.InSteps || _wide);

    /// <summary>Tests move the clock on their own. Normally the time between two frames counts.</summary>
    internal float? BrightnessStepSeconds { get; set; }
    /// <summary>Stops of change, measured brightness in stops, and one after the first measurement.</summary>
    internal IGraphicsBuffer? BrightnessBuffer => _finish?.Eye;
    private long FinishBytes => (_finish?.Bytes ?? 0) + AirBytes;

    private sealed record FinishSteps(IGraphicsComputePipeline Start, IGraphicsComputePipeline Shrink, IGraphicsComputePipeline Grow,
        IGraphicsComputePipeline Count, IGraphicsComputePipeline Adapt, IGraphicsComputePipeline Table, IGraphicsComputePipeline Colors, D3D12GraphicsPipeline Output)
    {
        internal void Dispose()
        {
            foreach (IDisposable step in (ReadOnlySpan<IDisposable>)[Start, Shrink, Grow, Count, Adapt, Table, Colors, Output]) step.Dispose();
        }
    }

    // Glow holds the shrunk picture in all sizes, Joined the same sizes together with everything wider.
    private sealed record FinishResources(IGraphicsWritableTexture Glow, IGraphicsWritableTexture Joined, IGraphicsWritableTexture Picture,
        IGraphicsWritableTexture Table, IGraphicsBuffer Bins, IGraphicsBuffer Eye)
    {
        internal long Bytes { get; } = SizeOf(Glow) + SizeOf(Joined) + SizeOf(Picture) + SizeOf(Table) + (SceneFinishShaders.BrightnessBins + 4) * 4;

        private static long SizeOf(IGraphicsWritableTexture texture)
        {
            long pixels = 0;
            for (int mip = 0; mip < texture.Description.MipCount; mip++) pixels += (long)texture.Description.MipWidth(mip) * texture.Description.MipHeight(mip);
            return pixels * texture.Description.BytesPerPixel;
        }

        internal void Dispose()
        {
            foreach (IDisposable resource in (ReadOnlySpan<IDisposable>)[Glow, Joined, Picture, Table, Bins, Eye]) resource.Dispose();
        }
    }

    private void CreateFinishResources()
    {
        if (!FinishesInSteps) return;
        int width = HalfOf(SceneWidth), height = HalfOf(SceneHeight);
        // The widest glow spans the same share of the picture at every resolution.
        int sizes = Math.Clamp(System.Numerics.BitOperations.Log2((uint)Math.Min(width, height)) - 2, 1, MostGlowSizes);
        var glow = new GraphicsWritableTextureDescription(width, height, GraphicsWritableTextureFormat.Rg11B10Float, sizes);
        _finish = new(CreateWritableTexture(glow), CreateWritableTexture(glow with { MipCount = Math.Max(1, sizes - 1) }),
            CreateWritableTexture(new(SceneWidth, SceneHeight, _wide ? GraphicsWritableTextureFormat.Rgba16Float : GraphicsWritableTextureFormat.Rgb10A2Unorm)),
            CreateWritableTexture(new(SceneFinishShaders.TableSize * SceneFinishShaders.TableSize, SceneFinishShaders.TableSize, GraphicsWritableTextureFormat.Rgba16Float)),
            CreateBuffer(new(SceneFinishShaders.BrightnessBins * 4) { Writable = true }), CreateBuffer(new(16) { Writable = true }));
        _tableContent = null;
        _forgetsBrightness = true;
    }

    private void ReleaseFinishResources() { _finish?.Dispose(); _finish = null; }

    /// <summary>The color step depends on haze and occlusion, so it changes together with the single pass.</summary>
    private void CreateFinishSteps()
    {
        ReleaseFinishSteps();
        if (!FinishesInSteps) return;
        _finishSteps = new(Step("GlowStart"), Step("GlowShrink"), Step("GlowGrow"), Step("BrightnessCount"), Step("BrightnessAdapt"), Step("LookTable"),
            SceneFinishShaders.CreateColors(this, _atmosphere, _ambientOcclusion.Enabled && !TemporalAntialiasing, _wide), (D3D12GraphicsPipeline)SceneFinishShaders.CreateOutput(this, _wide));

        IGraphicsComputePipeline Step(string name) => SceneFinishShaders.CreateStep(this, name);
    }

    private void ReleaseFinishSteps() { _finishSteps?.Dispose(); _finishSteps = null; }

    /// <summary>Everything before the window: afterwards the picture has its final colors in the size of the scene.</summary>
    private void RecordFinishSteps(D3D12GraphicsCommandContext context)
    {
        FinishResources use = _finish!;
        FinishSteps steps = _finishSteps!;
        EnterFramePass(GameFramePass.Finish);
        bool adapts = _postProcessing.Look.Exposure.Adapts && MayUseEarlierFrames;
        if (adapts) MeasureBrightness(context, use, steps);
        float strength = _postProcessing.GlowStrength;
        IGraphicsWritableTexture glow = strength > 0 ? RecordGlow(context, use, steps) : use.Joined;
        FillTable(context, use, steps);

        Span<float> constants = stackalloc float[SceneFinishShaders.ConstantCount + (ShowsAir ? SceneFinishShaders.AirConstantCount : 0)];
        WriteAtmosphereConstants(constants);
        if (ShowsAir) WriteAirRange(constants[SceneFinishShaders.ConstantCount..]);
        constants[32] = strength; constants[33] = GlowLimit; constants[34] = adapts ? 1 : 0; constants[35] = TemporalAntialiasing ? 1 : 0;
        MemoryMarshal.Cast<float, uint>(constants)[36] = (uint)WorldWidth; MemoryMarshal.Cast<float, uint>(constants)[37] = (uint)WorldHeight;
        constants[38] = _wide ? WidePeakNits / GraphicsHdrSettings.PaperWhite : 0; constants[39] = 0;
        context.SetComputePipeline(steps.Colors);
        context.SetComputeConstants(MemoryMarshal.Cast<float, uint>(constants));
        context.SetComputeBuffer(0, use.Eye);
        context.SetComputeTarget(0, DeclaredTarget(SceneTarget), SceneDescriptor);
        context.SetComputeTexture(1, glow);
        context.SetComputeTexture(2, use.Table);
        int slot = 3;
        if (_atmosphere.Enabled) context.SetComputeTarget(slot++, DeclaredTarget(_enlarged ? GameFrameTarget.OverlayDepth : GameFrameTarget.Depth), DepthDescriptor);
        if (_ambientOcclusion.Enabled && !TemporalAntialiasing) context.SetComputeTarget(slot++, DeclaredTarget(GameFrameTarget.Occlusion), _occlusionDescriptor);
        if (ShowsAir) context.SetComputeTexture(slot, _air!.Sum);
        context.SetComputeWritableTexture(0, use.Picture);
        Dispatch(context, WorldWidth, WorldHeight);
    }

    private void MeasureBrightness(D3D12GraphicsCommandContext context, FinishResources use, FinishSteps steps)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        float seconds = BrightnessStepSeconds ?? (float)Math.Min(.1, System.Diagnostics.Stopwatch.GetElapsedTime(_brightnessMeasured, now).TotalSeconds);
        _brightnessMeasured = now;
        if (_forgetsBrightness) { context.ClearBuffer(use.Bins); context.ClearBuffer(use.Eye); _forgetsBrightness = false; }
        context.SetComputePipeline(steps.Count);
        context.SetComputeConstants([(uint)WorldWidth, (uint)WorldHeight, BrightnessColumns, BrightnessRows]);
        context.SetComputeTarget(0, DeclaredTarget(SceneTarget), SceneDescriptor);
        context.SetComputeWritableBuffer(0, use.Bins);
        Dispatch(context, BrightnessColumns, BrightnessRows);
        GraphicsExposureRange range = _postProcessing.Look.Exposure;
        context.SetComputePipeline(steps.Adapt);
        context.SetComputeConstants(MemoryMarshal.Cast<float, uint>([range.Reference, range.Darker, range.Brighter, 1 - MathF.Exp(-seconds / AdaptationSeconds)]));
        context.SetComputeWritableBuffer(0, use.Bins);
        context.SetComputeWritableBuffer(1, use.Eye);
        context.Dispatch(1);
    }

    private IGraphicsWritableTexture RecordGlow(D3D12GraphicsCommandContext context, FinishResources use, FinishSteps steps)
    {
        GraphicsWritableTextureDescription size = use.Glow.Description;
        context.SetComputePipeline(steps.Start);
        context.SetComputeConstants([(uint)WorldWidth, (uint)WorldHeight, (uint)size.Width, (uint)size.Height, Bits(_sceneOutput.Exposure), Bits(GlowKnee), Bits(GlowBrightest)]);
        context.SetComputeTarget(0, DeclaredTarget(SceneTarget), SceneDescriptor);
        context.SetComputeWritableTexture(0, use.Glow);
        Dispatch(context, size.Width, size.Height);
        if (size.MipCount == 1) return use.Glow;
        context.SetComputePipeline(steps.Shrink);
        for (int mip = 1; mip < size.MipCount; mip++)
        {
            context.SetComputeConstants([(uint)size.MipWidth(mip - 1), (uint)size.MipHeight(mip - 1), (uint)size.MipWidth(mip), (uint)size.MipHeight(mip)]);
            context.SetComputeTexture(0, use.Glow, mip - 1);
            context.SetComputeWritableTexture(0, use.Glow, mip);
            Dispatch(context, size.MipWidth(mip), size.MipHeight(mip));
        }
        context.SetComputePipeline(steps.Grow);
        for (int mip = size.MipCount - 2; mip >= 0; mip--)
        {
            context.SetComputeConstants([(uint)size.MipWidth(mip + 1), (uint)size.MipHeight(mip + 1), (uint)size.MipWidth(mip), (uint)size.MipHeight(mip), Bits(WiderGlow)]);
            context.SetComputeTexture(0, use.Glow, mip);
            context.SetComputeTexture(1, mip == size.MipCount - 2 ? use.Glow : use.Joined, mip + 1);
            context.SetComputeWritableTexture(0, use.Joined, mip);
            Dispatch(context, size.MipWidth(mip), size.MipHeight(mip));
        }
        return use.Joined;

        static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);
    }

    private void FillTable(D3D12GraphicsCommandContext context, FinishResources use, FinishSteps steps)
    {
        // Only the colors count. Captures record what every step was given, so they always fill the table.
        GraphicsPostProcessingSettings look = _postProcessing with { Antialiasing = default, Glow = 0, Sharpness = 0 };
        if (!RecordsInput && _tableContent == (look, _sceneOutput.AcesFitted)) return;
        Span<float> constants = stackalloc float[16];
        constants.Clear();
        constants[1] = _sceneOutput.AcesFitted ? 1 : 0;
        WriteLookConstants(constants[4..]);
        context.SetComputePipeline(steps.Table);
        context.SetComputeConstants(MemoryMarshal.Cast<float, uint>(constants));
        context.SetComputeWritableTexture(0, use.Table);
        Dispatch(context, use.Table.Description.Width, use.Table.Description.Height);
        _tableContent = (look, _sceneOutput.AcesFitted);
    }

    private void WriteLookConstants(Span<float> values)
    {
        GraphicsColorLook look = _postProcessing.Look;
        values[0] = _postProcessing.WhiteBalance; values[1] = _postProcessing.Tint; values[2] = _postProcessing.Contrast; values[3] = _postProcessing.Saturation;
        look.ShadowTint.CopyTo(values[4..]); values[7] = look.Contrast;
        look.HighlightTint.CopyTo(values[8..]); values[11] = look.Saturation;
    }

    private void DrawFinishedPicture()
    {
        FinishResources use = _finish!;
        D3D12GraphicsPipeline pipeline = _finishSteps!.Output;
        var picture = (D3D12WritableTexture)use.Picture;
        picture.Use(_commandList, null, Vortice.Direct3D12.ResourceStates.AllShaderResource);
        UseResource(pipeline.Lifetime);
        _commandList.SetGraphicsRootSignature(pipeline.RootSignature);
        _commandList.SetPipelineState(pipeline.PipelineState);
        _commandList.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _commandList.SetDescriptorHeaps(_shaderResourceHeap);
        _commandList.SetGraphicsRootDescriptorTable(1, ShaderViewHandle(picture.ReadDescriptor(null)));
        if (ScaledScene) _commandList.SetGraphicsRootDescriptorTable(2, ShaderViewHandle(DepthDescriptor));
        ReadOnlySpan<float> constants = [_surfaceLifecycle.Width, _surfaceLifecycle.Height, _postProcessing.EdgeBlend, _postProcessing.DetailStrength, 1, 0, 0, 0];
        RecordCaptureInput(MemoryMarshal.AsBytes(constants));
        _commandList.SetGraphicsRoot32BitConstants(0, constants);
        _commandList.DrawInstanced(3, 1, 0, 0);
    }

    private static void Dispatch(D3D12GraphicsCommandContext context, int width, int height) =>
        context.Dispatch((width + GroupSize - 1) / GroupSize, (height + GroupSize - 1) / GroupSize);
}
