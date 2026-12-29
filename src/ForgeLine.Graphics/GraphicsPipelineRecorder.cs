namespace ForgeLine.Graphics;

/// <summary>
/// Collects the pipelines that renderers would create for the given settings. The list is used to compile their shaders
/// during the build and to create the pipelines before they are needed.
/// </summary>
public sealed class GraphicsPipelineRecorder(GraphicsSceneOutputSettings sceneOutput, GraphicsAtmosphereSettings atmosphere,
    GraphicsDirectionalShadowSettings directionalShadows, GraphicsLocalLightSettings localLights,
    GraphicsAmbientOcclusionSettings ambientOcclusion = default, bool temporalAntialiasing = false, bool sceneReflections = false) : IGraphicsPipelineFactory
{
    private readonly List<GraphicsPipelineDescription> _descriptions = [];
    private readonly List<GraphicsComputePipelineDescription> _computeDescriptions = [];

    public GraphicsSceneOutputSettings SceneOutput { get; } = sceneOutput;
    public GraphicsAtmosphereSettings Atmosphere { get; } = atmosphere;
    public GraphicsDirectionalShadowSettings DirectionalShadows { get; } = directionalShadows;
    public GraphicsLocalLightSettings LocalLights { get; } = localLights;
    public GraphicsAmbientOcclusionSettings AmbientOcclusion { get; } = ambientOcclusion;
    public bool TemporalAntialiasing { get; } = temporalAntialiasing;
    public bool SceneReflections { get; } = sceneReflections;
    public IReadOnlyList<GraphicsPipelineDescription> Descriptions => _descriptions;
    public IReadOnlyList<GraphicsComputePipelineDescription> ComputeDescriptions => _computeDescriptions;

    public static GraphicsPipelineRecorder For(IGraphicsPipelineFactory graphics)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        return new(graphics.SceneOutput, graphics.Atmosphere, graphics.DirectionalShadows, graphics.LocalLights, graphics.AmbientOcclusion,
            graphics.TemporalAntialiasing, graphics.SceneReflections);
    }

    public IGraphicsPipeline CreateGraphicsPipeline(GraphicsPipelineDescription description)
    {
        ArgumentNullException.ThrowIfNull(description);
        description.Validate();
        _descriptions.Add(description);
        return new RecordedPipeline(description);
    }

    public IGraphicsComputePipeline CreateComputePipeline(GraphicsComputePipelineDescription description)
    {
        ArgumentNullException.ThrowIfNull(description);
        description.Validate();
        _computeDescriptions.Add(description);
        return new RecordedComputePipeline(description);
    }

    private sealed record RecordedComputePipeline(GraphicsComputePipelineDescription Description) : IGraphicsComputePipeline
    {
        public void Dispose() { }
    }

    private sealed record RecordedPipeline(GraphicsPipelineDescription Description) : IGraphicsPipeline
    {
        public void Dispose() { }
    }
}
