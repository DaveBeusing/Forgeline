using System.Diagnostics;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice
{
    // Only the owner thread uses the dictionary; the tasks only create native objects.
    private readonly Dictionary<string, Task<NativePipeline>> _preparedPipelines = new(StringComparer.Ordinal);
    private D3D12PipelineCache? _pipelineCache;
    private Task _pipelineCacheWriting = Task.CompletedTask;

    internal int StoredPipelinesUsed => _pipelineCache?.LoadedCount ?? 0;

    public void PreparePipelines(IReadOnlyList<GraphicsPipelineDescription> descriptions)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(descriptions);
        if (_postFrameTape is not null) return;
        var started = new List<Task>();
        foreach (GraphicsPipelineDescription requested in descriptions)
        {
            requested.Validate();
            GraphicsPipelineDescription description = ForThisDevice(requested);
            string key = GraphicsPipelineKey.Create(description);
            if (_preparedPipelines.ContainsKey(key)) continue;
            Task<NativePipeline> task = Task.Run(() => CreateNativePipeline(description, key));
            _preparedPipelines.Add(key, task);
            started.Add(task);
        }
        if (started.Count == 0) return;
        long startedAt = Stopwatch.GetTimestamp();
        int storedBefore = StoredPipelinesUsed;
        started.Add(_pipelineCacheWriting);
        _pipelineCacheWriting = Task.WhenAll(started).ContinueWith(done =>
        {
            Console.WriteLine($"[graphics:pipelines-prepared] count={started.Count - 1} stored={StoredPipelinesUsed - storedBefore} " +
                string.Create(System.Globalization.CultureInfo.InvariantCulture, $"milliseconds={Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds:F1}"));
            // Creating a failed pipeline later reports its error to the caller.
            _ = done.Exception;
            _pipelineCache?.Save();
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    // A smaller world would choose coarser textures. The picture that several frames make together has room for the finer ones.
    private GraphicsPipelineDescription ForThisDevice(GraphicsPipelineDescription description) =>
        _configuration.KeepsInterfaceShare && description.AlphaBlendEnabled && description.TargetFormat == GraphicsFrameTargetFormat.Rgba8Unorm
            ? description with { AddsShare = true } : EnlargesOverTime && description.TargetFormat == GraphicsFrameTargetFormat.Rgba16Float && (description.PixelTextureCount > 0 || description.MaterialTable)
            ? description with { TextureLevelBias = TextureLevelBias } : description;

    private D3D12GraphicsPipeline CreatePreparedOrNew(GraphicsPipelineDescription description, long creationStarted)
    {
        string key = GraphicsPipelineKey.Create(description);
        NativePipeline native;
        if (_preparedPipelines.TryGetValue(key, out Task<NativePipeline>? prepared))
        {
            // The prepared objects stay for later renderers; each pipeline holds its own reference.
            native = prepared.GetAwaiter().GetResult().Share();
        }
        else
        {
            native = CreateNativePipeline(description, key);
            _pipelinesCreated++;
        }
        _pipelineCreationTicks += Stopwatch.GetTimestamp() - creationStarted;
        return new(this, description, native.RootSignature, native.State);
    }

    private NativePipeline CreateNativePipeline(GraphicsPipelineDescription description, string key) =>
        CreateNativePipeline(description, key, _pipelineCache);

    internal D3D12GraphicsPipeline CreateWithCache(GraphicsPipelineDescription description, D3D12PipelineCache cache)
    {
        NativePipeline native = CreateNativePipeline(description, GraphicsPipelineKey.Create(description), cache);
        return new(this, description, native.RootSignature, native.State);
    }

    private NativePipeline CreateNativePipeline(GraphicsPipelineDescription description, string key, D3D12PipelineCache? pipelineCache)
    {
        ID3D12RootSignature rootSignature = _device.CreateRootSignature(DescribeRootSignature(description));
        try
        {
            rootSignature.Name = "ForgeLine Graphics Root Signature";
            GraphicsPipelineStateDescription state = DescribeState(description, rootSignature, DescribeInputElements(description));
            ID3D12PipelineState pipelineState = pipelineCache is { } cache
                ? cache.Create(_device, key, state) : _device.CreateGraphicsPipelineState(state);
            pipelineState.Name = "ForgeLine Graphics Pipeline";
            return new(rootSignature, pipelineState);
        }
        catch
        {
            rootSignature.Dispose();
            throw;
        }
    }

    private void OpenPipelineCache(string directory)
    {
        using var adapter = _factory.EnumAdapterByLuid<IDXGIAdapter1>((Vortice.Luid)_device.AdapterLuid);
        AdapterDescription1 description = adapter.Description1;
        adapter.CheckInterfaceSupport<IDXGIDevice>(out long driver);
        _pipelineCache = D3D12PipelineCache.Open(_device, directory,
            $"1 {description.VendorId:X} {description.DeviceId:X} {description.SubsystemId:X} {description.Revision:X} {driver:X} {GraphicsShaders.Default.PackageHash ?? "source"}");
    }

    private void ReleasePreparedPipelines()
    {
        // Native creation cannot be interrupted, and the device must outlive it.
        _pipelineCacheWriting.Wait();
        foreach (Task<NativePipeline> prepared in _preparedPipelines.Values)
            if (prepared.IsCompletedSuccessfully) prepared.Result.Dispose();
        _preparedPipelines.Clear();
        _pipelineCache?.Save();
        _pipelineCache?.Dispose();
        _pipelineCache = null;
    }

    private static RootSignatureDescription1 DescribeRootSignature(GraphicsPipelineDescription description)
    {
        RootSignatureFlags rootSignatureFlags =
            RootSignatureFlags.AllowInputAssemblerInputLayout |
            RootSignatureFlags.DenyHullShaderRootAccess |
            RootSignatureFlags.DenyDomainShaderRootAccess |
            RootSignatureFlags.DenyGeometryShaderRootAccess |
            RootSignatureFlags.DenyAmplificationShaderRootAccess |
            RootSignatureFlags.DenyMeshShaderRootAccess;

        var rootParameters =
            new List<RootParameter1>();

        if (description.VertexRootConstantCount > 0)
        {
            rootParameters.Add(
                new RootParameter1(
                    new RootConstants(
                        0,
                        0,
                        checked((uint)description.VertexRootConstantCount)),
                    ShaderVisibility.Vertex));
            if (description.VertexConstantsInBuffer)
                rootParameters[0] = new RootParameter1(RootParameterType.ConstantBufferView, new RootDescriptor1(0, 0), ShaderVisibility.Vertex);
        }

        for (int slot = 0;
             slot < description.PixelTextureCount;
             slot++)
        {
            rootParameters.Add(
                new RootParameter1(
                    new RootDescriptorTable1(
                        new DescriptorRange1(
                            DescriptorRangeType.ShaderResourceView,
                            1,
                            checked((uint)slot))),
                    ShaderVisibility.Pixel));
        }

        if (description.DirectionalShadowReceiver)
        {
            rootParameters.Add(new RootParameter1(RootParameterType.ConstantBufferView, new RootDescriptor1(1, 0), ShaderVisibility.Pixel));
            rootParameters.Add(new RootParameter1(new RootDescriptorTable1(new DescriptorRange1(DescriptorRangeType.ShaderResourceView, 1, 15)), ShaderVisibility.Pixel));
        }

        if (description.SceneDepthReceiver)
        {
            rootParameters.Add(new RootParameter1(new RootDescriptorTable1(new DescriptorRange1(DescriptorRangeType.ShaderResourceView, 1, 15)), ShaderVisibility.Pixel));
            if (description.SceneColorReceiver)
                rootParameters.Add(new RootParameter1(new RootDescriptorTable1(new DescriptorRange1(DescriptorRangeType.ShaderResourceView, 1, 14)), ShaderVisibility.Pixel));
        }
        if (description.LocalLightReceiver)
        {
            // Shadow receivers already have the constants of the frame.
            if (description.SceneDepthReceiver)
                rootParameters.Add(new RootParameter1(RootParameterType.ConstantBufferView, new RootDescriptor1(1, 0), ShaderVisibility.Pixel));
            rootParameters.Add(new RootParameter1(RootParameterType.ShaderResourceView, new RootDescriptor1(0, 3), ShaderVisibility.Pixel));
        }

        if (description.MaterialTable)
        {
            rootParameters.Add(new RootParameter1(RootParameterType.ShaderResourceView, new RootDescriptor1(0, 2), ShaderVisibility.Pixel));
            // Entries of the heap come and go while frames are recorded and drawn.
            rootParameters.Add(new RootParameter1(new RootDescriptorTable1(new DescriptorRange1(DescriptorRangeType.ShaderResourceView, uint.MaxValue, 0, 1,
                0, DescriptorRangeFlags.DescriptorsVolatile | DescriptorRangeFlags.DataVolatile)),
                description.VertexTextures ? ShaderVisibility.All : ShaderVisibility.Pixel));
        }
        if (description.VertexShaderBuffer)
            rootParameters.Add(new RootParameter1(RootParameterType.ShaderResourceView, new RootDescriptor1(0, 4), ShaderVisibility.Vertex));

        StaticSamplerDescription[]? samplers =
            description.PixelTextureCount > 0 || description.MaterialTable || description.SceneColorReceiver
                ? [
                    new StaticSamplerDescription(
                        0,
                        Filter.Anisotropic,
                        TextureAddressMode.Wrap,
                        TextureAddressMode.Wrap,
                        TextureAddressMode.Wrap,
                        mipLODBias: description.TextureLevelBias,
                        maxAnisotropy: 8,
                        comparisonFunction: ComparisonFunction.Never,
                        shaderVisibility: ShaderVisibility.Pixel),
                    new StaticSamplerDescription(
                        1,
                        Filter.MinMagMipLinear,
                        TextureAddressMode.Clamp,
                        TextureAddressMode.Clamp,
                        TextureAddressMode.Clamp,
                        maxAnisotropy: 1,
                        comparisonFunction: ComparisonFunction.Never,
                        shaderVisibility: ShaderVisibility.Pixel)
                ]
                : null;

        return new RootSignatureDescription1(rootSignatureFlags,
            rootParameters.Count == 0 ? null : rootParameters.ToArray(), samplers);
    }

    private static InputElementDescription[] DescribeInputElements(GraphicsPipelineDescription description) => description.VertexElements
            .Select(
                static element =>
                    new InputElementDescription(
                        element.SemanticName,
                        checked((uint)element.SemanticIndex),
                        ToNativeFormat(element.Format),
                        checked((uint)element.OffsetInBytes),
                        checked((uint)element.InputSlot),
                        element.InputRate switch
                        {
                            GraphicsVertexInputRate.PerVertex =>
                                InputClassification.PerVertexData,
                            GraphicsVertexInputRate.PerInstance =>
                                InputClassification.PerInstanceData,
                            _ =>
                                throw new ArgumentOutOfRangeException(
                                    nameof(element),
                                    element.InputRate,
                                    "Unsupported graphics vertex input rate.")
                        },
                        checked((uint)element.InstanceStepRate)))
            .ToArray();

    private static GraphicsPipelineStateDescription DescribeState(GraphicsPipelineDescription description,
        ID3D12RootSignature rootSignature, InputElementDescription[] inputElements)
    {
        GraphicsPipelineStateDescription pipelineStateDescription = new()
        {
            RootSignature = rootSignature,
            VertexShader = description.VertexShader.Data,
            PixelShader = description.PixelShader.Data,
            InputLayout = new InputLayoutDescription(inputElements),
            SampleMask = uint.MaxValue,
            PrimitiveTopologyType = description.PrimitiveTopology switch
            {
                GraphicsPrimitiveTopology.TriangleList =>
                    PrimitiveTopologyType.Triangle,
                GraphicsPrimitiveTopology.LineList =>
                    PrimitiveTopologyType.Line,
                _ => throw new ArgumentOutOfRangeException(
                    nameof(description),
                    description.PrimitiveTopology,
                    "Unsupported graphics primitive topology.")
            },
            RasterizerState = description.CullMode switch
            {
                GraphicsCullMode.CounterClockwise =>
                    RasterizerDescription.CullCounterClockwise,
                GraphicsCullMode.None =>
                    RasterizerDescription.CullNone,
                GraphicsCullMode.Clockwise =>
                    RasterizerDescription.CullClockwise,
                _ => throw new ArgumentOutOfRangeException(
                    nameof(description),
                    description.CullMode,
                    "Unsupported graphics cull mode.")
            },
            BlendState = description.AlphaBlendEnabled
                ? BlendDescription.NonPremultiplied
                : BlendDescription.Opaque,
            DepthStencilState = description.DepthEnabled
                ? VisibleDepth(description.TargetFormat)
                : DepthStencilDescription.None,
            RenderTargetFormats = description.TargetFormat == GraphicsFrameTargetFormat.Depth32Float ? [] :
                [NativeFormat(description.TargetFormat)],
            DepthStencilFormat = DepthBufferFormat,
            SampleDescription = SampleDescription.Default
        };

        if (description.DepthAlwaysPass)
        {
            var depth = DepthStencilDescription.Default;
            depth.DepthFunc = ComparisonFunction.Always;
            pipelineStateDescription.DepthStencilState = depth;
        }
        if (description.DepthTest != GraphicsDepthTest.Visible)
        {
            var depth = VisibleDepth(description.TargetFormat);
            depth.DepthWriteMask = DepthWriteMask.Zero;
            if (description.DepthTest == GraphicsDepthTest.HiddenReadOnly) depth.DepthFunc = ComparisonFunction.Less;
            pipelineStateDescription.DepthStencilState = depth;
        }
        if (description.AddsShare)
        {
            // Colors stay the same. Alpha adds up to the share of a pixel that the interface covers.
            var blend = BlendDescription.NonPremultiplied;
            blend.RenderTarget[0].SourceBlendAlpha = Blend.One;
            blend.RenderTarget[0].DestinationBlendAlpha = Blend.InverseSourceAlpha;
            pipelineStateDescription.BlendState = blend;
        }
        if (description.MarksSurface)
        {
            // The alpha of the surface tells the final output transform how to treat the pixel.
            var blend = BlendDescription.NonPremultiplied;
            blend.RenderTarget[0].SourceBlendAlpha = Blend.Zero;
            blend.RenderTarget[0].DestinationBlendAlpha = Blend.One;
            pipelineStateDescription.BlendState = blend;
        }
        if (description.SceneDepthReceiver)
        {
            // A blended scene pixel must not retain the negative clear/debug
            // alpha sentinel consumed by the final output transform.
            var blend = BlendDescription.NonPremultiplied;
            blend.RenderTarget[0].SourceBlendAlpha = description.FadesSurfaceAlpha ? Blend.Zero : Blend.One;
            blend.RenderTarget[0].DestinationBlendAlpha = description.FadesSurfaceAlpha ? Blend.InverseSourceAlpha : Blend.Zero;
            pipelineStateDescription.BlendState = blend;
        }
        if (description.OverlaysLayer)
        {
            var blend = BlendDescription.NonPremultiplied;
            blend.RenderTarget[0].SourceBlend = Blend.One;
            blend.RenderTarget[0].DestinationBlend = Blend.SourceAlpha;
            blend.RenderTarget[0].SourceBlendAlpha = description.FadesSurfaceAlpha ? Blend.Zero : Blend.One;
            blend.RenderTarget[0].DestinationBlendAlpha = description.FadesSurfaceAlpha ? Blend.SourceAlpha : Blend.Zero;
            pipelineStateDescription.BlendState = blend;
        }
        return pipelineStateDescription;
    }

    private readonly record struct NativePipeline(ID3D12RootSignature RootSignature, ID3D12PipelineState State)
    {
        internal NativePipeline Share()
        {
            RootSignature.AddRef();
            State.AddRef();
            return new(new(RootSignature.NativePointer), new(State.NativePointer));
        }

        internal void Dispose()
        {
            State.Dispose();
            RootSignature.Dispose();
        }
    }

    internal static Format NativeFormat(GraphicsFrameTargetFormat format) => format switch
    {
        GraphicsFrameTargetFormat.Rgba16Float => Format.R16G16B16A16_Float,
        GraphicsFrameTargetFormat.Rg16Float => Format.R16G16_Float,
        GraphicsFrameTargetFormat.R8Unorm => Format.R8_UNorm,
        GraphicsFrameTargetFormat.Rg8Unorm => Format.R8G8_UNorm,
        GraphicsFrameTargetFormat.Rgb10A2Unorm => Format.R10G10B10A2_UNorm,
        GraphicsFrameTargetFormat.Rgba8Unorm => BackBufferFormat,
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    // Nearer pixels have the greater depth, except in shadow maps.
    private static DepthStencilDescription VisibleDepth(GraphicsFrameTargetFormat target)
    {
        var depth = DepthStencilDescription.Default;
        depth.DepthFunc = target == GraphicsFrameTargetFormat.Depth32Float ? ComparisonFunction.Less : ComparisonFunction.Greater;
        return depth;
    }
}
