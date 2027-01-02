using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Graphics;
using ForgeLine.Graphics.RenderContracts;

namespace ForgeLine.Presentation;

public readonly record struct WaterDiagnostics(int DrawCalls, int Triangles, int Ripples, double PreparationMilliseconds);

/// <summary>Draws the river of a map after everything solid. It reads the scene depth to know how deep the water is.</summary>
public sealed class WaterRenderer : IDisposable
{
    // View projection, scene light, depth range, camera, drift of the waves and color of the water.
    internal const int RootConstantCount = 16 + SceneLightingSettings.ShaderConstantCount + 2 + 4 + 4 + 4;
    private const int RippleStride = WaterRipples.Maximum * 16;
    private const double DriftSeconds = 5;
    /// <summary>Time between two waves that break at the shore.</summary>
    private const double SurfSeconds = 9;

    private readonly SceneLightingSettings _lighting;
    private readonly bool _moves;
    private readonly MapWater? _water;
    private readonly River[] _rivers = [];
    private readonly WaterRipples? _ripples;
    private readonly IGraphicsPipeline? _pipeline;
    private readonly IGraphicsBuffer[] _frames = [];
    private bool _disposed;

    private sealed record River(WaterSurfaceMesh Mesh, IGraphicsBuffer Vertices, IGraphicsBuffer Indices);

    /// <summary>Create it after the particles, because both share the readable scene depth.</summary>
    /// <summary>The color that the climate gives the water, or null for the one of the river.</summary>
    public Vector3? Color { get; init; }

    public WaterRenderer(IGraphicsDevice graphics, MapWater? water, SceneLightingSettings lighting, TerrainSurfaceDetailSettings detail, bool moves,
        LandscapeBelt? belt = null)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        lighting.Validate();
        (_water, _lighting, _moves) = (water, lighting, moves);
        if (water is null || !graphics.SupportsParticleRendering) return;
        graphics.ConfigureParticleDepth(true);
        _ripples = new(water);
        try
        {
            _pipeline = CreatePipeline(graphics, detail);
            foreach (MapWater river in water.Rivers)
            {
                var mesh = new WaterSurfaceMesh(river, lighting.DirectionToLight, belt);
                IGraphicsBuffer vertices = Static<WaterSurfaceMesh.Vertex>(mesh.Vertices, StaticGraphicsBufferUsage.Vertex);
                try { _rivers = [.. _rivers, new(mesh, vertices, Static<ushort>(mesh.Indices, StaticGraphicsBufferUsage.Index))]; }
                catch { vertices.Dispose(); throw; }
            }
            _frames = new IGraphicsBuffer[graphics.Diagnostics.Surface.BufferCount];
            for (int i = 0; i < _frames.Length; i++) _frames[i] = graphics.CreateBuffer(new(RippleStride, GraphicsBufferMemory.Upload));
        }
        catch { Dispose(); throw; }

        IGraphicsBuffer Static<T>(ReadOnlySpan<T> data, StaticGraphicsBufferUsage usage) where T : unmanaged
        {
            ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(data);
            return graphics.CreateInitializedStaticBuffer(new((ulong)bytes.Length, usage), bytes);
        }
    }

    public WaterDiagnostics Diagnostics { get; private set; }

    internal static IGraphicsPipeline CreatePipeline(IGraphicsPipelineFactory graphics, TerrainSurfaceDetailSettings detail)
    {
        string reflections = graphics.SceneReflections ? "#define SCENE_REFLECTIONS 1\n" : "";
        string defines = PresentationShaders.SceneDefines(graphics) + (detail.Enabled ? "#define DETAIL 1\n#define WAVES 4\n" : "#define DETAIL 0\n#define WAVES 2\n") +
            (graphics.LocalLights.Enabled ? "#define LOCAL_LIGHTS 1\n" : "") + reflections;
        var elements = new List<GraphicsVertexElement>
        {
            new("POSITION", 0, GraphicsVertexElementFormat.Float4, 0),
            new("TEXCOORD", 0, GraphicsVertexElementFormat.Float4, 16)
        };
        for (int i = 0; i < WaterRipples.Maximum; i++)
            elements.Add(new("RIPPLE", i, GraphicsVertexElementFormat.Float4, i * 16, 1, GraphicsVertexInputRate.PerInstance, 1));
        return graphics.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            PresentationShaders.Vertex("Water.vs.hlsl", "WaterVertex.hlsl", reflections), PresentationShaders.Pixel("Water.ps.hlsl", "WaterPixel.hlsl", defines))
        {
            VertexRootConstantCount = RootConstantCount, CullMode = GraphicsCullMode.None, AlphaBlendEnabled = true, SceneDepthReceiver = true,
            SceneColorReceiver = graphics.SceneReflections, LocalLightReceiver = graphics.LocalLights.Enabled,
            FadesSurfaceAlpha = graphics.AmbientOcclusion.Enabled && !graphics.TemporalAntialiasing,
            TargetFormat = PresentationShaders.SceneFormat(graphics), VertexElements = [.. elements]
        });
    }

    /// <summary>
    /// Returns true if water was drawn. Then the submission for readers of the scene depth is still open, so that the
    /// particles can follow, and the caller has to end it.
    /// </summary>
    /// <param name="passOpen">Wet ground has already opened the submission, with reflections.</param>
    public bool Render(IGraphicsCommandContext context, RtsCamera camera, RenderWorld world, double seconds, bool passOpen = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(world);
        Diagnostics = default;
        if (_pipeline is null || _ripples is null) return false;
        long started = Stopwatch.GetTimestamp();
        if (world.CurrentSnapshot is { } snapshot) _ripples.Observe(snapshot, seconds);
        CameraMatrices matrices = camera.GetMatrices(context.Width, context.Height);
        ViewFrustum frustum = ViewFrustum.FromViewProjection(matrices.ViewProjection);
        if (!Array.Exists(_rivers, river => Array.Exists(river.Mesh.Parts, part => frustum.Intersects(part.Bounds)))) return false;

        Span<Vector4> ripples = stackalloc Vector4[WaterRipples.Maximum];
        _ripples.Write(ripples, seconds);
        IGraphicsBuffer frame = _frames[context.FrameIndex];
        frame.SetData<Vector4>(ripples);
        Span<float> constants = stackalloc float[RootConstantCount];
        Matrix4x4 view = matrices.ViewProjection;
        MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(ref view, 1)).CopyTo(constants);
        _lighting.WriteShaderConstants(constants[16..]);
        (constants[30], constants[31]) = (-matrices.Projection.M33, matrices.Projection.M43);
        (constants[32], constants[33], constants[34]) = (camera.Position.X, camera.Position.Y, camera.Position.Z);
        Vector3 drift = Drift(_moves ? seconds : 0);
        (constants[36], constants[37], constants[38]) = (drift.X, drift.Y, drift.Z);
        constants[39] = _moves ? (float)(seconds / SurfSeconds % 1) : 0;
        Vector3 color = Color ?? _water!.Course.Color;
        (constants[40], constants[41], constants[42]) = (color.X, color.Y, color.Z);

        if (!passOpen) context.BeginParticlePass(reflects: true);
        context.MarkTiming(GraphicsTimingPass.Terrain);
        context.SetPipeline(_pipeline);
        context.SetVertexConstants(constants);
        context.SetVertexBuffer(frame, RippleStride, 0, inputSlot: 1);
        int draws = 0, triangles = 0;
        foreach (River river in _rivers)
        {
            WaterSurfaceMesh.Part[] parts = river.Mesh.Parts;
            if (!Array.Exists(parts, part => frustum.Intersects(part.Bounds))) continue;
            context.SetVertexBuffer(river.Vertices, WaterSurfaceMesh.Vertex.Stride);
            context.SetIndexBuffer(river.Indices, GraphicsIndexFormat.SixteenBit);
            for (int i = 0; i < parts.Length; i++)
            {
                if (!frustum.Intersects(parts[i].Bounds)) continue;
                WaterSurfaceMesh.Part part = parts[i];
                int count = part.IndexCount;
                // Neighboring parts share one draw call.
                while (i + 1 < parts.Length && frustum.Intersects(parts[i + 1].Bounds)) count += parts[++i].IndexCount;
                context.DrawIndexedInstanced(count, 1, part.FirstIndex);
                draws++;
                triangles += count / 3;
            }
        }
        context.MarkTiming(GraphicsTimingPass.Particles);
        Diagnostics = new(draws, triangles, _ripples.Count, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return true;
    }

    /// <summary>
    /// Two pictures of the waves move with the water for a few seconds and then start again. Each is invisible while it
    /// jumps back. X and Y are their movements in seconds, Z is the share of the second.
    /// </summary>
    internal static Vector3 Drift(double seconds)
    {
        double first = seconds / DriftSeconds, second = first + .5;
        first -= Math.Floor(first);
        second -= Math.Floor(second);
        return new((float)((first - .5) * DriftSeconds), (float)((second - .5) * DriftSeconds), (float)Math.Abs(first * 2 - 1));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (IGraphicsBuffer? frame in _frames) frame?.Dispose();
        foreach (River river in _rivers) { river.Vertices.Dispose(); river.Indices.Dispose(); }
        _pipeline?.Dispose();
    }
}
