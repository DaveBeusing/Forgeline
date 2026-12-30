namespace ForgeLine.Graphics;

public enum GraphicsPrimitiveTopology
{
    TriangleList,
    LineList
}

public enum GraphicsCullMode
{
    CounterClockwise,
    None,
    Clockwise
}

public enum GraphicsDepthTest
{
    /// <summary>Draws visible pixels and writes their depth.</summary>
    Visible,
    /// <summary>Draws visible pixels and leaves depth unchanged.</summary>
    VisibleReadOnly,
    /// <summary>Draws only pixels behind existing depth and leaves depth unchanged.</summary>
    HiddenReadOnly
}

public sealed record GraphicsPipelineDescription(
    GraphicsShaderBytecode VertexShader,
    GraphicsShaderBytecode PixelShader)
{
    public IReadOnlyList<GraphicsVertexElement> VertexElements { get; init; } =
        Array.Empty<GraphicsVertexElement>();

    public int VertexRootConstantCount { get; init; }

    public int PixelTextureCount { get; init; }

    /// <summary>The pixel shader reads materials and textures by number, see MaterialTable.hlsli.</summary>
    public bool MaterialTable { get; init; }
    /// <summary>The vertex shader reads textures by number too.</summary>
    public bool VertexTextures { get; init; }

    /// <summary>The vertex shader reads a byte buffer at t0 in space 4, see <see cref="IGraphicsCommandContext.SetVertexShaderBuffer"/>.</summary>
    public bool VertexShaderBuffer { get; init; }

    public GraphicsPrimitiveTopology PrimitiveTopology { get; init; } =
        GraphicsPrimitiveTopology.TriangleList;

    public GraphicsCullMode CullMode { get; init; } =
        GraphicsCullMode.CounterClockwise;

    public bool DepthEnabled { get; init; }
    public bool DepthAlwaysPass { get; init; }
    public GraphicsDepthTest DepthTest { get; init; }

    /// <summary>
    /// Blends over the color already drawn. Together with <see cref="GraphicsDepthTest.VisibleReadOnly"/> it draws a
    /// mark on a surface: the surface keeps its depth and its alpha.
    /// </summary>
    public bool AlphaBlendEnabled { get; init; }

    internal bool MarksSurface => AlphaBlendEnabled && DepthTest == GraphicsDepthTest.VisibleReadOnly;

    public bool SceneDepthReceiver { get; init; }
    /// <summary>The pixel shader also reads the copy of the scene for reflections, at t14.</summary>
    public bool SceneColorReceiver { get; init; }
    /// <summary>The pixel shader reads the small lights of the frame, see LocalLightLists.hlsli. Shadow receivers and readers of the scene depth can.</summary>
    public bool LocalLightReceiver { get; init; }
    /// <summary>With ambient occlusion, the alpha of the scene is the share of sky light. Particles cover that share.</summary>
    public bool FadesSurfaceAlpha { get; init; }

    /// <summary>Lays a finished layer over the scene. Its color is added, its alpha is the share of the scene that stays visible.</summary>
    public bool OverlaysLayer { get; init; }

    public bool VertexConstantsInBuffer { get; init; }
    public bool DirectionalShadowReceiver { get; init; }

    /// <summary>Negative values choose finer texture levels. The device sets it when a smaller world becomes a picture of full size.</summary>
    internal float TextureLevelBias { get; init; }
    /// <summary>Blended interface also writes how much of each pixel it covers.</summary>
    internal bool AddsShare { get; init; }

    public GraphicsFrameTargetFormat TargetFormat { get; init; } = GraphicsFrameTargetFormat.Rgba8Unorm;

    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(VertexShader);
        ArgumentNullException.ThrowIfNull(PixelShader);
        ArgumentNullException.ThrowIfNull(VertexElements);
        if (!Enum.IsDefined(PrimitiveTopology)) throw new ArgumentOutOfRangeException(nameof(PrimitiveTopology));
        if (VertexConstantsInBuffer && VertexRootConstantCount == 0)
            throw new ArgumentException("Buffered vertex constants require a nonzero constant count.");
        if (DepthAlwaysPass && !DepthEnabled) throw new ArgumentException("Always-pass depth requires depth writes.");
        if (VertexTextures && !MaterialTable) throw new ArgumentException("Vertex shaders read textures from the material table.");
        if (!Enum.IsDefined(DepthTest)) throw new ArgumentOutOfRangeException(nameof(DepthTest));
        if (DepthTest != GraphicsDepthTest.Visible && (!DepthEnabled || DepthAlwaysPass || TargetFormat == GraphicsFrameTargetFormat.Depth32Float))
            throw new ArgumentException("Read-only depth tests require a color pipeline with depth enabled.");
        if (TargetFormat is not (GraphicsFrameTargetFormat.Rgba8Unorm or GraphicsFrameTargetFormat.Rgb10A2Unorm or GraphicsFrameTargetFormat.Rgba16Float or GraphicsFrameTargetFormat.Depth32Float or
            GraphicsFrameTargetFormat.Rg16Float or GraphicsFrameTargetFormat.R8Unorm or GraphicsFrameTargetFormat.Rg8Unorm))
            throw new ArgumentOutOfRangeException(nameof(TargetFormat));
        if (TargetFormat == GraphicsFrameTargetFormat.Depth32Float && (!DepthEnabled || AlphaBlendEnabled || DirectionalShadowReceiver))
            throw new ArgumentException("Shadow depth pipelines require depth writes and cannot blend or sample themselves.");
        if (DirectionalShadowReceiver && (!VertexConstantsInBuffer || VertexRootConstantCount == 0 || PixelTextureCount > 15))
            throw new ArgumentException("Shadow receivers use buffered frame constants and reserve texture register t15.");
        if (SceneDepthReceiver && (DepthEnabled || DirectionalShadowReceiver || PixelTextureCount > 15 || !AlphaBlendEnabled || TargetFormat == GraphicsFrameTargetFormat.Depth32Float))
            throw new ArgumentException("Scene-depth receivers require a blended color pipeline without depth writes and reserve t15.");
        if (SceneColorReceiver && (!SceneDepthReceiver || TargetFormat != GraphicsFrameTargetFormat.Rgba16Float || PixelTextureCount > 14))
            throw new ArgumentException("Reflections of the scene require a reader of the scene depth in the linear scene and reserve t14.");
        if (FadesSurfaceAlpha && !SceneDepthReceiver && !OverlaysLayer) throw new ArgumentException("Only particles cover the sky light of a surface.");
        if (OverlaysLayer && (!AlphaBlendEnabled || DepthEnabled || SceneDepthReceiver || TargetFormat != GraphicsFrameTargetFormat.Rgba16Float))
            throw new ArgumentException("A layer over the scene requires blending in the linear scene without a depth test.");
        if (LocalLightReceiver && !SceneDepthReceiver && !DirectionalShadowReceiver) throw new ArgumentException("Local lights require a shadow receiver or a reader of the scene depth.");
        if (TargetFormat == GraphicsFrameTargetFormat.Rgba16Float && AlphaBlendEnabled && !SceneDepthReceiver && !MarksSurface && !OverlaysLayer)
            throw new NotSupportedException("Linear blending requires the depth-aware particle path or a read-only surface mark.");

        if (VertexShader.Stage != GraphicsShaderStage.Vertex)
        {
            throw new ArgumentException(
                "The vertex-shader bytecode must use the vertex stage.",
                nameof(VertexShader));
        }

        if (PixelShader.Stage != GraphicsShaderStage.Pixel)
        {
            throw new ArgumentException(
                "The pixel-shader bytecode must use the pixel stage.",
                nameof(PixelShader));
        }

        if (VertexRootConstantCount < 0 || VertexRootConstantCount > 64)
        {
            throw new ArgumentOutOfRangeException(
                nameof(VertexRootConstantCount),
                "Vertex root constants must use between zero and 64 32-bit values.");
        }

        if (PixelTextureCount < 0 || PixelTextureCount > 16)
        {
            throw new ArgumentOutOfRangeException(
                nameof(PixelTextureCount),
                "Pixel texture count must be between zero and sixteen.");
        }

        if ((VertexConstantsInBuffer ? 2 : VertexRootConstantCount) +
            PixelTextureCount + (DirectionalShadowReceiver ? 3 : 0) + (SceneDepthReceiver ? 1 : 0) + (SceneColorReceiver ? 1 : 0) + (LocalLightReceiver ? SceneDepthReceiver ? 4 : 2 : 0) + (MaterialTable ? D3D12GraphicsDevice.MaterialTableRootWords : 0) + (VertexShaderBuffer ? 2 : 0) >
            64)
        {
            throw new ArgumentException(
                "D3D12 root-signature cost exceeds 64 DWORDs; root constants and pixel descriptor tables must fit within the hardware root-signature budget.");
        }

        if (!Enum.IsDefined(CullMode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(CullMode),
                CullMode,
                "Unsupported graphics cull mode.");
        }

        var semantics = new HashSet<(string Name, int Index)>();
        foreach (GraphicsVertexElement element in VertexElements)
        {
            element.Validate();
            if (!semantics.Add((element.SemanticName.ToUpperInvariant(), element.SemanticIndex)))
                throw new ArgumentException($"Duplicate vertex shader input '{element.SemanticName}{element.SemanticIndex}'.");
        }
    }
}
