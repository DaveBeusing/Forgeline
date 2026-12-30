using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Graphics;
using ForgeLine.Graphics.RenderContracts;

namespace ForgeLine.Presentation;

/// <summary>Moves clouds over the map: their shadows and the light in the haze at any zoom, and thin clouds below a high camera.</summary>
public sealed class CloudRenderer : IDisposable
{
    /// <summary>Camera distance at which the first clouds show, and at which they are complete.</summary>
    internal const float LayerStartMeters = 1100, LayerFullMeters = 2200;
    /// <summary>The most that a cloud hides of what lies below it.</summary>
    internal const float MostOpacity = .11f;
    private const int RootConstantCount = 16 + 4 * 4;
    /// <summary>Extra shadow of a completely covered sky, which the environment of a map can ask for.</summary>
    private const float CoverShadow = .15f;
    private const float WhiteShare = .7f;

    private readonly IGraphicsPipeline? _pipeline;
    private readonly SceneLightingSettings _lighting;
    private readonly float _shadow;
    private readonly bool _enabled;

    public CloudRenderer(IGraphicsDevice graphics, SceneLightingSettings lighting, bool enabled, float cloudCover = 0)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        lighting.Validate();
        (_lighting, _enabled) = (lighting, enabled);
        _shadow = Shadow(lighting, cloudCover);
        // Without readable depth nothing transparent can follow the solid world. The shadows still work.
        if (!enabled || !graphics.SupportsParticleRendering) return;
        graphics.ConfigureParticleDepth(true);
        _pipeline = CreatePipeline(graphics);
    }

    internal static IGraphicsPipeline CreatePipeline(IGraphicsPipelineFactory graphics) =>
        graphics.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            PresentationShaders.Vertex("CloudLayer.hlsl", "CloudLayerVertex.hlsl"),
            PresentationShaders.Pixel("CloudLayer.hlsl", "CloudLayerPixel.hlsl", PresentationShaders.SceneDefines(graphics)))
        {
            VertexRootConstantCount = RootConstantCount, CullMode = GraphicsCullMode.None, AlphaBlendEnabled = true, SceneDepthReceiver = true,
            FadesSurfaceAlpha = graphics.AmbientOcclusion.Enabled && !graphics.TemporalAntialiasing,
            TargetFormat = PresentationShaders.SceneFormat(graphics)
        });

    internal static float Shadow(in SceneLightingSettings lighting, float cloudCover) =>
        MathF.Min(lighting.CloudShadow + CoverShadow * cloudCover, GraphicsCloudFrame.MostShadow);

    internal static float LayerOpacity(float cameraDistance)
    {
        float share = Math.Clamp((cameraDistance - LayerStartMeters) / (LayerFullMeters - LayerStartMeters), 0, 1);
        return MostOpacity * share * share * (3 - 2 * share);
    }

    /// <summary>Call after the shadow pass and before lit air and the first world draw.</summary>
    public void Prepare(IGraphicsCommandContext context, double visualSeconds)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_enabled && _shadow > 0 && context.ReceivesClouds) context.SetClouds(new(WindField.CloudOffset(visualSeconds), _shadow));
    }

    /// <summary>Returns true if clouds were drawn. Then the submission for readers of the scene depth is still open.</summary>
    public bool Render(IGraphicsCommandContext context, RtsCamera camera, double visualSeconds, bool passOpen = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(camera);
        float opacity = LayerOpacity(camera.Distance);
        if (_pipeline is null || opacity <= 0 || _shadow <= 0 || camera.Position.Y < GraphicsCloudFrame.HeightMeters * 1.2f) return false;
        Span<float> constants = stackalloc float[RootConstantCount];
        Matrix4x4 view = camera.GetMatrices(context.Width, context.Height).ViewProjection;
        MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(ref view, 1)).CopyTo(constants);
        // White, lit by the sky and by the sun from above.
        Vector3 light = (_lighting.AmbientColor * _lighting.AmbientIntensity + _lighting.DirectionalColor * (_lighting.DirectionalIntensity / MathF.PI)) * WhiteShare;
        new Vector4(light, opacity).CopyTo(constants[16..]);
        new GraphicsCloudFrame(WindField.CloudOffset(visualSeconds), _shadow).ShaderValues.CopyTo(constants[20..]);
        new Vector4(camera.Position.X, camera.Position.Z, 0, camera.Distance * 12).CopyTo(constants[24..]);
        (constants[28], constants[29]) = (_lighting.Exposure, _lighting.ToneMapping == SceneToneMappingMode.AcesFitted ? 1 : 0);
        if (!passOpen) context.BeginParticlePass(reflects: false);
        context.MarkTiming(GraphicsTimingPass.Other);
        context.SetPipeline(_pipeline);
        context.SetVertexConstants(constants);
        context.Draw(6);
        context.MarkTiming(GraphicsTimingPass.Particles);
        return true;
    }

    public void Dispose() => _pipeline?.Dispose();
}
