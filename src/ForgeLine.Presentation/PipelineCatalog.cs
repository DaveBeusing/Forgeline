using ForgeLine.Graphics;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.Presentation.WorldTables;

namespace ForgeLine.Presentation;

/// <summary>
/// Every pipeline of the game. A renderer that adds one lists it here, so that its shaders are compiled with the build
/// and the pipeline is ready before it is first drawn.
/// </summary>
public static class PipelineCatalog
{
    /// <summary>The pipelines of a match on a device that already has its scene settings.</summary>
    public static IReadOnlyList<GraphicsPipelineDescription> Describe(
        IGraphicsPipelineFactory graphics, TerrainSurfaceDetailSettings terrainDetail, WorldEnvironmentSettings environment)
    {
        var recorder = GraphicsPipelineRecorder.For(graphics);
        WorldEnvironmentSettings appearance = environment with { ReceivesLocalLights = recorder.LocalLights.Enabled, ReceivesMarks = recorder.LocalLights.Marks > 0 };
        TerrainMaterialPipeline.CreateTerrainPipeline(recorder, terrainDetail, appearance);
        TerrainMaterialPipeline.CreateTerrainPipeline(recorder, terrainDetail with { Landscape = true }, appearance);
        if (recorder.SceneReflections && terrainDetail.Enabled) TerrainMaterialPipeline.CreateReflectionPipeline(recorder, terrainDetail);
        InstanceMaterialPipeline.CreatePipeline(recorder, appearance);
        InstanceMaterialPipeline.CreateTexturedPipeline(recorder, appearance);
        InstanceMaterialPipeline.CreateTexturedPipeline(recorder, appearance, posed: true);
        FoliageMaterialPipeline.Create(recorder, appearance);
        ViewCardPipeline.Create(recorder, appearance, foliage: false);
        ViewCardPipeline.Create(recorder, appearance, foliage: true);
        DecalMaterialPipeline.Create(recorder, appearance);
        GroundCoverPipeline.Create(recorder, appearance);
        foreach (bool posed in (ReadOnlySpan<bool>)[false, true])
        {
            UnitHighlightPipeline.Create(recorder, hiddenOnly: true, posed);
            UnitHighlightPipeline.Create(recorder, hiddenOnly: false, posed);
            if (recorder.TemporalAntialiasing) InstanceMotionPipeline.Create(recorder, posed);
        }
        if (recorder.DirectionalShadows.Enabled)
        {
            TerrainMaterialPipeline.CreateShadowPipeline(recorder);
            DirectionalShadowCasterPipeline.Create(recorder);
            DirectionalShadowCasterPipeline.Create(recorder, foliage: true);
            DirectionalShadowCasterPipeline.Create(recorder, views: true);
            DirectionalShadowCasterPipeline.Create(recorder, posed: true);
        }
        GpuParticleRenderer.CreatePipeline(recorder);
        GpuParticleRenderer.CreatePipeline(recorder, hasSheet: true);
        if (recorder.SceneOutput.Enabled)
        {
            GpuParticleRenderer.CreatePipeline(recorder, hasSheet: false, forSmoke: true);
            GpuParticleRenderer.CreatePipeline(recorder, hasSheet: true, forSmoke: true);
            SmokeLayerShader.Create(recorder);
        }
        WaterRenderer.CreatePipeline(recorder, terrainDetail);
        foreach (bool depth in (ReadOnlySpan<bool>)[false, true])
        {
            DebugDrawRenderer.CreateScreenLinePipeline(recorder, depth);
            DebugDrawRenderer.CreatePipeline(recorder, depth);
        }
        SightPreviewRenderer.CreatePipeline(recorder);
        CloudRenderer.CreatePipeline(recorder);
        CreateInterface(recorder);
        return recorder.Descriptions;
    }

    /// <summary>The compute pipelines. They do not depend on the settings.</summary>
    public static IReadOnlyList<GraphicsComputePipelineDescription> DescribeCompute()
    {
        var recorder = new GraphicsPipelineRecorder(new(false, 1, true), GraphicsAtmosphereSettings.Default, default, default);
        LocalLightClusters.CreatePipeline(recorder).Dispose();
        new DepthPyramid(recorder).Dispose();
        WorldTableShaders.CreateChanges(recorder);
        WorldTableShaders.CreateInstances(recorder, keepsPlaces: false);
        WorldTableShaders.CreateInstances(recorder, keepsPlaces: true);
        WorldTableShaders.CreateMotion(recorder);
        for (int step = 0; step < WorldTableShaders.SelectionSteps; step++) WorldTableShaders.CreateSelection(recorder, step);
        for (int step = 0; step < WorldTableShaders.ScenerySteps; step++) WorldTableShaders.CreateScenery(recorder, step);
        ParticleClouds.CreatePipeline(recorder);
        SceneFinishShaders.CreateAll(recorder);
        AirVolumeShaders.CreateAll(recorder);
        SpeedTest.CreatePipeline(recorder);
        return recorder.ComputeDescriptions;
    }

    /// <summary>
    /// The pipelines of every combination of quality settings, on capable and on limited devices. Cloud cover and wetness
    /// are freely chosen numbers and not part of any preset; their shaders are compiled when someone sets them.
    /// </summary>
    public static IEnumerable<Func<IReadOnlyList<GraphicsPipelineDescription>>> DescribeAll()
    {
        var known = new HashSet<(bool Linear, bool Shadows, bool Lights, bool Marks, bool Atmosphere, bool Scaled, bool Detail, GraphicsAmbientOcclusionSettings Occlusion, bool Temporal, bool Reflections)>();
        foreach (RenderQuality quality in Enum.GetValues<RenderQuality>())
        foreach (DirectionalShadowQuality? shadows in (DirectionalShadowQuality?[])[null, DirectionalShadowQuality.Disabled, DirectionalShadowQuality.Medium])
        foreach (AtmosphereQuality? atmosphere in (AtmosphereQuality?[])[null, AtmosphereQuality.Disabled, AtmosphereQuality.Height])
        foreach (bool? lights in (bool?[])[null, false, true])
        foreach (bool? detail in (bool?[])[null, false, true])
        foreach (AmbientOcclusionQuality? occlusion in (AmbientOcclusionQuality?[])[null, AmbientOcclusionQuality.Disabled, AmbientOcclusionQuality.Low, AmbientOcclusionQuality.High, AmbientOcclusionQuality.Ultra])
        foreach (float scale in (float[])[1, .75f])
        foreach (bool temporal in (bool[])[false, true])
        foreach (bool supported in (bool[])[false, true])
        {
            RenderQualityProfile profile = new RenderQualitySettings
            {
                Quality = quality, Shadows = shadows, Atmosphere = atmosphere, LocalLights = lights, SurfaceDetail = detail, AmbientOcclusion = occlusion, ResolutionScale = scale,
                // Without a choice, smaller pictures are smoothed over time as well.
                Antialiasing = temporal ? AntialiasingMode.Temporal : scale < 1 ? AntialiasingMode.Low : null
            }.Resolve(supported, software: false, 1920, 1080, 3);
            // A device may lack local lights although the profile asks for them.
            foreach (bool lit in profile.LocalLights.HasLists ? (bool[])[false, true] : [false])
            {
                if (!known.Add((profile.LinearScene, profile.Shadows.Enabled, lit && profile.LocalLights.Enabled, lit && profile.LocalLights.Marks > 0, profile.Atmosphere != AtmosphereQuality.Disabled,
                    profile.ResolutionScale < 1, profile.TerrainDetail.Enabled, profile.AmbientOcclusion, profile.PostProcessing.Temporal, profile.Reflections))) continue;
                var settings = new GraphicsPipelineRecorder(new(profile.LinearScene, 1, true, profile.ResolutionScale, profile.VariableScale),
                    GraphicsAtmosphereSettings.Default with { Quality = profile.Atmosphere }, profile.Shadows,
                    lit ? profile.LocalLights : default, profile.AmbientOcclusion, profile.PostProcessing.Temporal, profile.Reflections);
                yield return () =>
                {
                    IReadOnlyList<GraphicsPipelineDescription> match = Describe(settings, profile.TerrainDetail, profile.Environment);
                    // The device creates its composition as soon as it gets the scene settings.
                    if (settings.SceneOutput.Enabled)
                    {
                        SceneCompositeShader.CreatePipeline(settings);
                        SceneFinishShaders.CreateOutput(settings);
                        // A display with a wide brightness range can come at any time.
                        SceneFinishShaders.CreateOutput(settings, wide: true);
                        SceneFinishShaders.CreateWideOutput(settings, scene: true);
                        SceneFinishShaders.CreateWideOutput(settings, scene: false);
                        SceneBackgroundShader.CreatePipeline(settings);
                    }
                    if (settings.AmbientOcclusion.Enabled)
                    {
                        AmbientOcclusionShaders.CreateSearch(settings);
                        AmbientOcclusionShaders.CreateSmoothing(settings);
                    }
                    if (settings.TemporalAntialiasing)
                    {
                        TemporalBlendShader.CreatePipeline(settings);
                        TemporalBlendShader.CreateCopy(settings);
                    }
                    if (settings.SceneReflections) SceneReflectionShader.CreateCopy(settings);
                    return [.. match, .. settings.Descriptions];
                };
            }
        }
    }

    private static void CreateInterface(GraphicsPipelineRecorder recorder)
    {
        FlatColorPipeline.Create(recorder);
        FlatColorPipeline.Create(recorder, GraphicsCullMode.CounterClockwise);
        UiTextBatch.CreatePipeline(recorder, highContrast: false);
        UiTextBatch.CreatePipeline(recorder, highContrast: true);
        UiSkinBatch.CreatePipeline(recorder);
        FrontendMenuBackground.CreatePipeline(recorder);
        StudioVideoPipeline.Create(recorder);
    }
}
