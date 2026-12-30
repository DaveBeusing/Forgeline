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
    /// <summary>True if several smaller pictures become one of the size of the window.</summary>
    bool EnlargesOverTime => TemporalAntialiasing && (SceneOutput.ResolutionScale < 1 || SceneOutput.VariableScale);
    /// <summary>True if water and wet ground can mirror the picture around them.</summary>
    bool SceneReflections => false;

    IGraphicsPipeline CreateGraphicsPipeline(GraphicsPipelineDescription description);

    /// <summary>True if compute pipelines, writable buffers and copies between buffers can be used.</summary>
    bool SupportsCompute => false;

    IGraphicsComputePipeline CreateComputePipeline(GraphicsComputePipelineDescription description) =>
        throw new NotSupportedException("This graphics device does not support compute pipelines.");
}
