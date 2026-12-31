using ForgeLine.Graphics;
using ForgeLine.Presentation;

namespace ForgeLine.Client;

internal interface IClientWorldPassRecorder
{
    /// <summary>Returns the draw calls. One of them draws many pieces of ground, and each piece counts as a caster.</summary>
    int TerrainShadow(IGraphicsCommandContext context, GraphicsDirectionalShadowFrame frame, int maximumDraws, bool kept, out int casters);
    void InstanceShadows(IGraphicsCommandContext context, GraphicsDirectionalShadowFrame frame, int maximumCasters, int maximumDraws, ShadowPart part = ShadowPart.All);
    /// <summary>Decides which views use shadows of earlier frames.</summary>
    KeptShadowPlan PlanShadows(IGraphicsCommandContext context, in GraphicsShadowCascades cascades) => default;
    void Terrain(IGraphicsCommandContext context);
    void Instances(IGraphicsCommandContext context);
    /// <summary>Without a camera there is no earlier picture yet, and the positions are only remembered.</summary>
    void Motion(IGraphicsCommandContext context, GraphicsMotionCamera? camera);
    void Particles(IGraphicsCommandContext context);
}

// Fixed synchronous execution, not a registry of allegedly implemented effects.
internal static class ClientWorldPassSequence
{
    internal static void Record<T>(IGraphicsCommandContext context, GraphicsAtmosphereView? atmosphere,
        GraphicsShadowCascades? shadow, GraphicsDirectionalShadowSettings shadows, ref T recorder,
        GraphicsAmbientOcclusionView? occlusion = null, GraphicsTemporalView? temporal = null)
        where T : struct, IClientWorldPassRecorder
    {
        ArgumentNullException.ThrowIfNull(context);
        shadows.Validate(); atmosphere?.Validate(); shadow?.Validate();
        if (shadows.Enabled != shadow.HasValue)
            throw new ArgumentException("Enabled shadows require a matching frame input; disabled shadows must not submit one.");
        context.BeginPass(GraphicsFramePass.World);
        if (atmosphere.HasValue) context.SetAtmosphereView(atmosphere.Value);
        if (temporal.HasValue) context.SetTemporalView(temporal.Value);
        if (occlusion.HasValue) context.SetAmbientOcclusionView(occlusion.Value);
        if (shadow is { } cascades)
        {
            context.BeginDirectionalShadowPass(cascades);
            try
            {
                KeptShadowPlan plan = cascades.Strength > 0 ? recorder.PlanShadows(context, cascades) : default;
                // Most of it is drawn only now and then, so it may be more.
                int mostCasters = (plan.Kept != 0 ? GraphicsDirectionalShadowSettings.KeptShare : 1) * shadows.MaximumCasters;
                int terrainBudget = Math.Min(128, Math.Min(shadows.MaximumDraws, mostCasters));
                for (int i = 0; i < cascades.Count; i++)
                {
                    if (!plan.Renews(i)) continue;
                    context.RenewKeptShadow(i);
                    DrawAll(ref recorder, cascades[i], kept: true);
                }
                if (plan.Kept != 0) context.UseKeptShadows(plan.Kept);
                // A fully faded shadow still needs its cleared target, but no casters.
                for (int i = 0; cascades.Strength > 0 && i < cascades.Count; i++)
                {
                    if (i > 0) context.SelectShadowCascade(i);
                    if (plan.Keeps(i)) recorder.InstanceShadows(context, cascades[i], mostCasters, shadows.MaximumDraws, ShadowPart.Moving);
                    else DrawAll(ref recorder, cascades[i], kept: false);
                }

                void DrawAll(ref T recorder, GraphicsDirectionalShadowFrame view, bool kept)
                {
                    int draws = recorder.TerrainShadow(context, view, terrainBudget, kept, out int casters);
                    if (draws < 0 || draws > terrainBudget || casters < 0)
                        throw new InvalidOperationException("Terrain shadow submission exceeded its existing draw/caster budget.");
                    recorder.InstanceShadows(context, view, Math.Max(0, mostCasters - casters), shadows.MaximumDraws - draws, kept ? ShadowPart.Still : ShadowPart.All);
                }
            }
            finally { context.EndDirectionalShadowPass(); }
        }
        recorder.Terrain(context);
        recorder.Instances(context);
        if (temporal.HasValue)
        {
            GraphicsMotionCamera? motion = context.BeginMotionPass();
            recorder.Motion(context, motion);
            if (motion.HasValue) context.EndMotionPass();
        }
        recorder.Particles(context);
        // D3D12 executes its existing composition draw and restores native overlay
        // targets/depth here. No world submission is allowed after this marker.
        context.BeginPass(GraphicsFramePass.Overlay);
    }
}

internal readonly struct ClientWorldPassRecorder(TerrainRenderer terrain, SimpleInstanceRenderer instances,
    ParticleVfxRenderer particles, LocalLightRenderer lights, RenderWorld world, RtsCamera camera, float alpha, double visualSeconds,
    GroundCoverRenderer? cover = null, WaterRenderer? water = null, KeptShadows? keptShadows = null, AirLightRenderer? air = null, CloudRenderer? clouds = null, ReliefStep relief = ReliefStep.None) : IClientWorldPassRecorder
{
    public int TerrainShadow(IGraphicsCommandContext context, GraphicsDirectionalShadowFrame frame, int maximumDraws, bool kept, out int casters)
    {
        int draws = terrain.RenderShadow(context, frame, maximumDraws, kept);
        casters = draws == 0 ? 0 : terrain.LastShadowPatches;
        return draws;
    }
    public KeptShadowPlan PlanShadows(IGraphicsCommandContext context, in GraphicsShadowCascades cascades) =>
        keptShadows?.Plan(context, cascades, camera, terrain, instances) ?? default;
    public void InstanceShadows(IGraphicsCommandContext context, GraphicsDirectionalShadowFrame frame, int maximumCasters, int maximumDraws, ShadowPart part)
    {
        context.MarkTiming(GraphicsTimingPass.ObjectShadows);
        instances.RenderShadow(context, camera, world, alpha, frame, maximumCasters, maximumDraws, visualSeconds, part);
    }

    public void Terrain(IGraphicsCommandContext context)
    {
        // Terrain is the first receiver, so the lights and marks of this frame go in right before it.
        lights.Render(context, world, camera, alpha, visualSeconds, terrain);
        clouds?.Prepare(context, visualSeconds);
        if (relief < ReliefStep.AirLight) air?.Render(context, world, camera, visualSeconds);
        context.MarkTiming(GraphicsTimingPass.Terrain);
        terrain.Render(context, camera);
    }

    public void Instances(IGraphicsCommandContext context)
    {
        context.MarkTiming(GraphicsTimingPass.Objects);
        instances.Render(context, camera, world, alpha, visualSeconds, particles);
        // Last, so that everything in front has already hidden most of its blades.
        cover?.Render(context, camera, world, visualSeconds);
        context.MarkTiming(GraphicsTimingPass.Other);
    }

    public void Motion(IGraphicsCommandContext context, GraphicsMotionCamera? camera)
    {
        if (camera is { } cameras) instances.RenderMotion(context, cameras);
        else instances.SkipMotion();
    }

    public void Particles(IGraphicsCommandContext context)
    {
        // Puddles and water lie below every cloud and read the same scene depth, so all share one submission.
        bool open = relief < ReliefStep.Reflections && terrain.RenderReflections(context, camera);
        open |= water?.Render(context, camera, world, visualSeconds, open) ?? false;
        open |= clouds?.Render(context, camera, visualSeconds, open) ?? false;
        particles.Render(context, camera, open);
        if (open) context.EndParticlePass();
    }
}
