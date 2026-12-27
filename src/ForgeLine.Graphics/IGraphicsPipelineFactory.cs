namespace ForgeLine.Graphics;

/// <summary>What pipeline creation needs from a device. <see cref="GraphicsPipelineRecorder"/> fulfils it without one.</summary>
public interface IGraphicsPipelineFactory
{
    GraphicsSceneOutputSettings SceneOutput => new(false, 1, true);
    GraphicsAtmosphereSettings Atmosphere => GraphicsAtmosphereSettings.Default;
    GraphicsDirectionalShadowSettings DirectionalShadows => default;
    GraphicsLocalLightSettings LocalLights => default;
    GraphicsAmbientOcclusionSettings AmbientOcclusion => default;
    /// <summary>True if renderers have to write the motion of their objects.</summary>
    bool TemporalAntialiasing => false;

    IGraphicsPipeline CreateGraphicsPipeline(GraphicsPipelineDescription description);

    IGraphicsComputePipeline CreateComputePipeline(GraphicsComputePipelineDescription description) =>
        throw new NotSupportedException("This graphics device does not support compute pipelines.");
}
