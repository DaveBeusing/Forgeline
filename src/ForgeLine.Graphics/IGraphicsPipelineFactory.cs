namespace ForgeLine.Graphics;

/// <summary>What pipeline creation needs from a device. <see cref="GraphicsPipelineRecorder"/> fulfils it without one.</summary>
public interface IGraphicsPipelineFactory
{
    GraphicsSceneOutputSettings SceneOutput => new(false, 1, true);
    GraphicsAtmosphereSettings Atmosphere => GraphicsAtmosphereSettings.Default;
    GraphicsDirectionalShadowSettings DirectionalShadows => default;
    GraphicsLocalLightSettings LocalLights => default;

    IGraphicsPipeline CreateGraphicsPipeline(GraphicsPipelineDescription description);
}
