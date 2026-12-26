using ForgeLine.Graphics;
using ForgeLine.Presentation;

namespace ForgeLine.Client;

internal interface IClientWorldPassRecorder
{
    int TerrainShadow(IGraphicsCommandContext context, GraphicsDirectionalShadowFrame frame, int maximumDraws);
    void InstanceShadows(IGraphicsCommandContext context, GraphicsDirectionalShadowFrame frame, int maximumCasters, int maximumDraws);
    void Terrain(IGraphicsCommandContext context);
    void PrepareParticles(IGraphicsCommandContext context);
    void Instances(IGraphicsCommandContext context);
    void Particles(IGraphicsCommandContext context);
}

// Fixed synchronous execution, not a registry of allegedly implemented effects.
internal static class ClientWorldPassSequence
{
    internal static void Record<T>(IGraphicsCommandContext context, GraphicsAtmosphereView? atmosphere,
        GraphicsDirectionalShadowFrame? shadow, GraphicsDirectionalShadowSettings shadows, ref T recorder)
        where T : struct, IClientWorldPassRecorder
    {
        ArgumentNullException.ThrowIfNull(context);
        shadows.Validate(); atmosphere?.Validate(); shadow?.Validate();
        if (shadows.Enabled != shadow.HasValue)
            throw new ArgumentException("Enabled shadows require a matching frame input; disabled shadows must not submit one.");
        context.BeginPass(GraphicsFramePass.World);
        if (atmosphere.HasValue) context.SetAtmosphereView(atmosphere.Value);
        if (shadow is { } shadowFrame)
        {
            context.BeginDirectionalShadowPass(shadowFrame);
            try
            {
                int terrainBudget = Math.Min(128, Math.Min(shadows.MaximumDraws, shadows.MaximumCasters));
                // A fully faded shadow still needs its cleared target, but no casters.
                int draws = shadowFrame.Strength > 0 ? recorder.TerrainShadow(context, shadowFrame, terrainBudget) : 0;
                if (draws < 0 || draws > terrainBudget)
                    throw new InvalidOperationException("Terrain shadow submission exceeded its existing draw/caster budget.");
                if (shadowFrame.Strength > 0)
                    recorder.InstanceShadows(context, shadowFrame, shadows.MaximumCasters - draws, shadows.MaximumDraws - draws);
            }
            finally { context.EndDirectionalShadowPass(); }
        }
        recorder.Terrain(context);
        recorder.PrepareParticles(context);
        recorder.Instances(context);
        recorder.Particles(context);
        // D3D12 executes its existing composition draw and restores native overlay
        // targets/depth here. No world submission is allowed after this marker.
        context.BeginPass(GraphicsFramePass.Overlay);
    }
}

internal readonly struct ClientWorldPassRecorder(TerrainRenderer terrain, SimpleInstanceRenderer instances,
    ParticleVfxRenderer particles, LocalLightRenderer lights, RenderWorld world, RtsCamera camera, float alpha, double visualSeconds,
    double particleDelta, bool paused) : IClientWorldPassRecorder
{
    public int TerrainShadow(IGraphicsCommandContext context, GraphicsDirectionalShadowFrame frame, int maximumDraws) =>
        terrain.RenderShadow(context, frame, maximumDraws);
    public void InstanceShadows(IGraphicsCommandContext context, GraphicsDirectionalShadowFrame frame, int maximumCasters, int maximumDraws)
    {
        context.MarkTiming(GraphicsTimingPass.ObjectShadows);
        instances.RenderShadow(context, camera, world, alpha, frame, maximumCasters, maximumDraws, visualSeconds);
    }

    public void Terrain(IGraphicsCommandContext context)
    {
        // Terrain is the first receiver, so the lights of this frame go in right before it.
        lights.Render(context, world, camera, alpha, visualSeconds);
        context.MarkTiming(GraphicsTimingPass.Terrain);
        terrain.Render(context, camera);
    }

    public void PrepareParticles(IGraphicsCommandContext context) =>
        particles.Prepare(world, camera, context.Width, context.Height, particleDelta, paused);
    public void Instances(IGraphicsCommandContext context)
    {
        context.MarkTiming(GraphicsTimingPass.Objects);
        instances.Render(context, camera, world, alpha, visualSeconds, particles);
        context.MarkTiming(GraphicsTimingPass.Other);
    }

    public void Particles(IGraphicsCommandContext context) => particles.Render(context, camera);
}
