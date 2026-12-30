namespace ForgeLine.Graphics;

/// <summary>The passes of the game. The names appear in graphics debuggers.</summary>
internal enum GameFramePass
{
    Clear,
    Shadows,
    CopyShadows,
    World,
    Motion,
    TemporalBlend,
    CopyTemporalPicture,
    CopyReflection,
    Particles,
    Smoke,
    SmokeBlend,
    CopyScene,
    CopyWorldDepth,
    // Come before the temporal blend if there is one.
    OcclusionSearch,
    OcclusionSmoothing,
    Finish,
    Composition,
    CopyComposedPicture,
    Overlay,
    CopyPicture,
    Present
}

internal enum GameFrameTarget { Picture, Scene, Depth, OverlayDepth, Shadows, OcclusionSearch, Occlusion, Motion, Reflection, Smoke, Enlarged }

/// <summary>Everything the order of a frame depends on. Two equal keys give the same graph.</summary>
internal readonly record struct GameFrameKey(int Width, int Height, int BufferCount, bool LinearScene, float ResolutionScale,
    bool Atmosphere, bool ParticleDepth, int ShadowResolution, bool KeepTargets, int ShadowCascades = 1, bool AmbientOcclusion = false, bool Temporal = false, bool Reflections = false, bool Finish = false, bool Air = false, bool Enlarges = false, bool ContactShadows = false);

/// <summary>
/// Declares the frame of the game. Passes that copy targets for diagnostics are always declared, so they never change
/// the memory layout. A frame may leave out passes, and the barriers follow what really ran.
/// </summary>
internal sealed class GameFrame
{
    private readonly int[] _passes = new int[Enum.GetValues<GameFramePass>().Length];
    private readonly int[] _targets = new int[Enum.GetValues<GameFrameTarget>().Length];

    internal GameFrame(GameFrameKey key)
    {
        Key = key;
        Array.Fill(_passes, -1); Array.Fill(_targets, -1);
        var plan = new GraphicsFramePlan(key.Width, key.Height, key.BufferCount, key.LinearScene, key.ShadowResolution,
            key.Atmosphere || key.ParticleDepth, key.ResolutionScale, key.ShadowCascades, key.AmbientOcclusion, key.Temporal, key.Reflections && key.ParticleDepth, key.LinearScene && key.ParticleDepth, key.Enlarges, key.ContactShadows);
        OcclusionBytes = (plan.OcclusionSearch?.PayloadBytes ?? 0) + (plan.Occlusion?.PayloadBytes ?? 0);
        TemporalBytes = (plan.Motion?.PayloadBytes ?? 0) + (plan.History?.PayloadBytes ?? 0);
        var graph = new FrameGraphBuilder();

        FrameTargetContent picture = Target(GameFrameTarget.Picture, plan.Output, external: true);
        FrameTargetContent depth = Target(GameFrameTarget.Depth, plan.Depth);
        // Without a linear scene the world draws straight into the picture.
        FrameTargetContent color = plan.Scene is { } scene ? Target(GameFrameTarget.Scene, scene) : picture;
        FrameTargetContent? overlayDepth = plan.OverlayDepth is { } overlay ? Target(GameFrameTarget.OverlayDepth, overlay) : null;
        FrameTargetContent? shadows = plan.Shadow is { } shadow ? Target(GameFrameTarget.Shadows, shadow) : null;

        Pass(GameFramePass.Clear).Writes(color, FrameTargetUse.RenderTarget).Writes(depth, FrameTargetUse.DepthWrite);
        if (shadows is { } map)
        {
            Pass(GameFramePass.Shadows, GraphicsTimingPass.TerrainShadows).Writes(map, FrameTargetUse.DepthWrite);
            Pass(GameFramePass.CopyShadows).Reads(map, FrameTargetUse.CopySource).UsedOutsideTheFrame();
        }
        var world = Pass(GameFramePass.World).Changes(color, FrameTargetUse.RenderTarget).Changes(depth, FrameTargetUse.DepthWrite);
        if (shadows is { } readMap) world.Reads(readMap, key.Air ? FrameTargetUse.ShaderRead : FrameTargetUse.PixelShaderRead);
        color = color.Next; depth = depth.Next;
        FrameTargetContent? occlusion = null;
        if (plan.Motion is { } moved)
        {
            FrameTargetContent motion = Target(GameFrameTarget.Motion, moved);
            Pass(GameFramePass.Motion, GraphicsTimingPass.TemporalAntialiasing).Writes(motion, FrameTargetUse.RenderTarget).Changes(depth, FrameTargetUse.DepthWrite);
            depth = depth.Next;
            Occlude();
            var blend = Pass(GameFramePass.TemporalBlend, GraphicsTimingPass.TemporalAntialiasing).Reads(color, FrameTargetUse.PixelShaderRead)
                .Reads(depth, FrameTargetUse.PixelShaderRead).Reads(motion, FrameTargetUse.PixelShaderRead).UsedOutsideTheFrame();
            if (occlusion is { } blended) blend.Reads(blended, FrameTargetUse.PixelShaderRead);
            // Particles are drawn on top of the calm picture. They never enter the history, so they leave no trails.
            var copy = Pass(GameFramePass.CopyTemporalPicture, GraphicsTimingPass.TemporalAntialiasing);
            if (plan.Enlarged is { } enlarged)
            {
                // From here on everything has the size of the window, so particles, water and glow do not have to know about the smaller world.
                color = Target(GameFrameTarget.Enlarged, enlarged);
                copy.Reads(depth, FrameTargetUse.PixelShaderRead).Writes(color, FrameTargetUse.RenderTarget).Writes(overlayDepth!.Value, FrameTargetUse.DepthWrite);
                depth = overlayDepth.Value;
            }
            else
            {
                copy.Writes(color.Next, FrameTargetUse.RenderTarget);
                color = color.Next;
            }
        }
        if (key.ParticleDepth)
        {
            FrameTargetContent? mirrored = null;
            if (plan.Reflection is { } small)
            {
                mirrored = Target(GameFrameTarget.Reflection, small);
                Pass(GameFramePass.CopyReflection, GraphicsTimingPass.Terrain).Reads(color, FrameTargetUse.PixelShaderRead).Writes(mirrored.Value, FrameTargetUse.RenderTarget);
            }
            var particles = Pass(GameFramePass.Particles, GraphicsTimingPass.Particles).Changes(color, FrameTargetUse.RenderTarget)
                .Reads(depth, FrameTargetUse.PixelShaderRead);
            if (mirrored is { } reflection) particles.Reads(reflection, FrameTargetUse.PixelShaderRead);
            color = color.Next;
            if (plan.Smoke is { } clouds)
            {
                // Frames with little smoke leave both passes out.
                FrameTargetContent smoke = Target(GameFrameTarget.Smoke, clouds);
                Pass(GameFramePass.Smoke, GraphicsTimingPass.Particles).Reads(depth, FrameTargetUse.PixelShaderRead).Writes(smoke, FrameTargetUse.RenderTarget);
                Pass(GameFramePass.SmokeBlend, GraphicsTimingPass.Particles).Changes(color, FrameTargetUse.RenderTarget)
                    .Reads(depth, FrameTargetUse.PixelShaderRead).Reads(smoke, FrameTargetUse.PixelShaderRead);
                color = color.Next;
            }
        }
        if (key.LinearScene)
        {
            Pass(GameFramePass.CopyScene).Reads(color, FrameTargetUse.CopySource).UsedOutsideTheFrame();
            Pass(GameFramePass.CopyWorldDepth).Reads(depth, FrameTargetUse.CopySource).UsedOutsideTheFrame();
            if (!key.Temporal) Occlude();
            if (key.Finish)
            {
                // Glow, exposure and colors. What it writes belongs to the pass, not to the frame.
                var finish = Pass(GameFramePass.Finish, GraphicsTimingPass.Composition).Reads(color, FrameTargetUse.ShaderRead).UsedOutsideTheFrame();
                if (key.Atmosphere) finish.Reads(depth, FrameTargetUse.ShaderRead);
                if (!key.Temporal && occlusion is { } corners) finish.Reads(corners, FrameTargetUse.ShaderRead);
            }
            var composition = Pass(GameFramePass.Composition, GraphicsTimingPass.Composition)
                .Reads(color, FrameTargetUse.PixelShaderRead).Writes(picture, FrameTargetUse.RenderTarget);
            if (!key.Temporal && occlusion is { } darkening) composition.Reads(darkening, FrameTargetUse.PixelShaderRead);
            if (key.Atmosphere || overlayDepth.HasValue && !key.Enlarges || !key.Temporal && occlusion.HasValue) composition.Reads(depth, FrameTargetUse.PixelShaderRead);
            if (!key.Enlarges && overlayDepth is { } upscaled) composition.Writes(upscaled, FrameTargetUse.DepthWrite);
            Pass(GameFramePass.CopyComposedPicture).Reads(picture, FrameTargetUse.CopySource).UsedOutsideTheFrame();
        }
        else picture = color;
        Pass(GameFramePass.Overlay, GraphicsTimingPass.Overlay).Changes(picture, FrameTargetUse.RenderTarget)
            .Changes(overlayDepth ?? depth, FrameTargetUse.DepthWrite);
        picture = picture.Next;
        Pass(GameFramePass.CopyPicture).Reads(picture, FrameTargetUse.CopySource).UsedOutsideTheFrame();
        Pass(GameFramePass.Present).Reads(picture, FrameTargetUse.Present).UsedOutsideTheFrame();
        Graph = graph.Build();

        void Occlude()
        {
            if (plan.OcclusionSearch is not { } half || plan.Occlusion is not { } full) return;
            FrameTargetContent search = Target(GameFrameTarget.OcclusionSearch, half);
            occlusion = Target(GameFrameTarget.Occlusion, full);
            Pass(GameFramePass.OcclusionSearch, GraphicsTimingPass.AmbientOcclusion)
                .Reads(depth, FrameTargetUse.PixelShaderRead).Writes(search, FrameTargetUse.RenderTarget);
            Pass(GameFramePass.OcclusionSmoothing, GraphicsTimingPass.AmbientOcclusion).Reads(depth, FrameTargetUse.PixelShaderRead)
                .Reads(search, FrameTargetUse.PixelShaderRead).Writes(occlusion.Value, FrameTargetUse.RenderTarget);
        }

        FrameTargetContent Target(GameFrameTarget target, GraphicsFrameTargetDescriptor description, bool external = false)
        {
            FrameTargetContent first = graph.AddTarget(target.ToString(), description, external, key.KeepTargets);
            _targets[(int)target] = first.Target;
            return first;
        }

        FrameGraphPassDeclaration Pass(GameFramePass pass, GraphicsTimingPass timing = GraphicsTimingPass.Other)
        {
            var declaration = graph.AddPass(pass.ToString(), timing);
            _passes[(int)pass] = declaration.Index;
            return declaration;
        }
    }

    internal GameFrameKey Key { get; }
    internal long OcclusionBytes { get; }
    internal long TemporalBytes { get; }
    internal FrameGraph Graph { get; }
    /// <summary>Index in the graph, or -1 if the current settings have no such pass.</summary>
    internal int IndexOf(GameFramePass pass) => _passes[(int)pass];
    internal int IndexOf(GameFrameTarget target) => _targets[(int)target];
}
