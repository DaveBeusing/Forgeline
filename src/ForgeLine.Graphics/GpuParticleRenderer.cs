using ForgeLine.Graphics.RenderContracts;
using System.Numerics;
using System.Runtime.InteropServices;

namespace ForgeLine.Graphics;

// Immutable conditions of one picture. The vertex shader evaluates the remaining motion;
// no particle positions are read back or written by gameplay.
[StructLayout(LayoutKind.Sequential)]
public readonly record struct GraphicsParticle(Vector4 OriginAge, Vector4 VelocityLife, Vector4 Color, Vector4 Shape)
{
    public const int SizeInBytes = 64;
    private const int LayerSteps = 64;
    internal const int MostLayers = 64;

    /// <summary>An alpha for a particle that covers as much as this many equal ones behind each other.</summary>
    public static float StandFor(float alpha, float layers) => layers == 1 ? alpha :
        2 + MathF.Floor(Math.Clamp(layers, 0, MostLayers) * LayerSteps + .5f) + Math.Clamp(alpha, 0, .999f);

    internal void Validate()
    {
        // A crater draws the earth around it too, and its second number holds its shape instead of a speed.
        float maximumRadius = Shape.Z switch { 13 => 64, 9 => 48, >= ParticlePicture.SheetKind => 28, _ => 16 };
        if (!Finite(OriginAge) || OriginAge.W < 0 || !Finite(VelocityLife) || VelocityLife.W is < .05f or > 15 ||
            !Finite(Color) || Color.W is < 0 or > 1 and < 2 or > 3 + MostLayers * LayerSteps || Color.X < 0 || Color.Y < 0 || Color.Z < 0 ||
            !Finite(Shape) || Shape.X <= 0 || Shape.X > maximumRadius || MathF.Abs(Shape.Y) > (Shape.Z == 9 ? 2_047 : 20) ||
            Shape.Z is < 0 or > 14 && !ParticlePicture.TryRead(Shape.Z, out _))
            throw new ArgumentException("Particle initial conditions must be finite and bounded.");
    }
    private static bool Finite(Vector4 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) && float.IsFinite(value.W);
}

/// <summary>
/// Particles that are already in a buffer, for example because a compute step wrote them. First come those behind the large
/// smoke, then the smoke, which may be drawn at half resolution, and then those in front of it.
/// </summary>
public readonly record struct GraphicsParticleCloud(IGraphicsBuffer? Buffer, int OffsetInBytes, int Count, int SmokeStart = 0, int SmokeCount = 0);

public sealed class GpuParticleRenderer : IDisposable
{
    private readonly IGraphicsPipeline _pipeline;
    private readonly IGraphicsPipeline? _smokePipeline;
    private readonly IGraphicsBuffer _indices;
    private readonly IGraphicsBuffer[] _frames;
    private readonly IGraphicsTexture[] _sheet;
    private readonly int _capacity;
    private bool _disposed;

    /// <summary>Light from three sides with cover, light from the other sides with glow, and motion between the frames.</summary>
    public const int SheetTextureCount = 3;

    /// <param name="sheet">The pictures for particles of a sheet kind. Without them such particles stay invisible.</param>
    public GpuParticleRenderer(IGraphicsDevice graphics, int capacity, IReadOnlyList<GraphicsTextureData>? sheet = null)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        if (capacity is < 1 or > 8192) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (!graphics.SupportsParticleRendering) throw new NotSupportedException("GPU particles require readable scene depth.");
        if (sheet is not null && sheet.Count != SheetTextureCount) throw new ArgumentException("A particle sheet has three textures.", nameof(sheet));
        _capacity = capacity;
        graphics.ConfigureParticleDepth(true);
        _frames = new IGraphicsBuffer[graphics.Diagnostics.Surface.BufferCount];
        _sheet = new IGraphicsTexture[sheet is null ? 0 : SheetTextureCount];
        IGraphicsPipeline? pipeline = null, smoke = null; IGraphicsBuffer? indices = null;
        try
        {
            pipeline = CreatePipeline(graphics, hasSheet: sheet is not null);
            if (graphics.SceneOutput.Enabled) smoke = CreatePipeline(graphics, hasSheet: sheet is not null, forSmoke: true);
            ReadOnlySpan<ushort> quadIndices = [0, 1, 2, 2, 1, 3];
            indices = graphics.CreateInitializedStaticBuffer(
                new(12, StaticGraphicsBufferUsage.Index), MemoryMarshal.AsBytes(quadIndices));
            for (int i = 0; i < _frames.Length; i++) _frames[i] = graphics.CreateBuffer(new(checked((ulong)capacity * 64), GraphicsBufferMemory.Upload));
            for (int i = 0; i < _sheet.Length; i++) _sheet[i] = graphics.CreateTexture(sheet![i]);
            _pipeline = pipeline; _smokePipeline = smoke; _indices = indices;
        }
        catch { foreach (var texture in _sheet) texture?.Dispose(); foreach (var frame in _frames) frame?.Dispose(); indices?.Dispose(); smoke?.Dispose(); pipeline?.Dispose(); throw; }
    }

    public static IGraphicsPipeline CreatePipeline(IGraphicsPipelineFactory graphics) => CreatePipeline(graphics, hasSheet: false);

    /// <summary>With ambient occlusion, the alpha of the scene is the share of sky light until the composition.</summary>
    internal static bool CoversSkyLight(IGraphicsPipelineFactory graphics) => graphics.AmbientOcclusion.Enabled && !graphics.TemporalAntialiasing;

    /// <summary>The procedural variant needs no sheet resources and leaves sheet kinds invisible.</summary>
    /// <param name="forSmoke">Draws into the layer of half resolution, whose alpha is what the smoke lets through.</param>
    public static IGraphicsPipeline CreatePipeline(IGraphicsPipelineFactory graphics, bool hasSheet, bool forSmoke = false) => graphics.CreateGraphicsPipeline(new(
        GraphicsShaders.Default.Compile(GraphicsShaderText.Read(typeof(GpuParticleRenderer).Assembly, "Particle.vs.hlsl"),
            GraphicsShaderStage.Vertex, "VSMain", "ParticleVertex.hlsl"),
        GraphicsShaders.Default.Compile((hasSheet ? "" : "#define PARTICLE_NO_SHEET\n") +
            (graphics.LocalLights.Enabled ? "#define PARTICLE_LOCAL_LIGHTS\n" : "") + (forSmoke ? "#define PARTICLE_HALF\n" : "") + GraphicsShaderText.Read(typeof(GpuParticleRenderer).Assembly, "Particle.ps.hlsl"),
            GraphicsShaderStage.Pixel, "PSMain", "ParticlePixel.hlsl"))
    {
        VertexRootConstantCount = 32, PixelTextureCount = hasSheet ? SheetTextureCount : 0, CullMode = GraphicsCullMode.None, AlphaBlendEnabled = true, SceneDepthReceiver = true,
        LocalLightReceiver = graphics.LocalLights.Enabled,
        FadesSurfaceAlpha = forSmoke || CoversSkyLight(graphics),
        TargetFormat = graphics.SceneOutput.Enabled ? GraphicsFrameTargetFormat.Rgba16Float : GraphicsFrameTargetFormat.Rgba8Unorm,
        VertexElements = [new("TEXCOORD",0,GraphicsVertexElementFormat.Float4,0,0,GraphicsVertexInputRate.PerInstance,1),
            new("TEXCOORD",1,GraphicsVertexElementFormat.Float4,16,0,GraphicsVertexInputRate.PerInstance,1),
            new("COLOR",0,GraphicsVertexElementFormat.Float4,32,0,GraphicsVertexInputRate.PerInstance,1),
            new("TEXCOORD",2,GraphicsVertexElementFormat.Float4,48,0,GraphicsVertexInputRate.PerInstance,1)]
    });

    /// <summary>Whether the last picture had its large smoke at half resolution.</summary>
    public bool DrawsSmokeSmall { get; private set; }

    /// <summary>Draws of the last picture, with the one that lays the smoke over the scene.</summary>
    public int DrawCalls { get; private set; }

    public long BufferBytes => (long)_capacity * 64 * _frames.Length + 12;

    public void Render(IGraphicsCommandContext context, ReadOnlySpan<GraphicsParticle> particles, Matrix4x4 viewProjection,
        Vector3 right, Vector3 up, float projectionA, float projectionB, float exposure, bool aces, bool linearOutput,
        Vector3 cameraPosition = default, Vector3 directionToLight = default, bool passOpen = false, GraphicsParticleCloud cloud = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(context);
        if (particles.Length > _capacity || (uint)context.FrameIndex >= (uint)_frames.Length) throw new ArgumentOutOfRangeException(nameof(particles));
        if (particles.IsEmpty && cloud.Count == 0) return;
        foreach (float value in MemoryMarshal.Cast<Matrix4x4,float>(MemoryMarshal.CreateReadOnlySpan(ref viewProjection,1)))
            if(!float.IsFinite(value)) throw new ArgumentException("Particle projection must be finite.",nameof(viewProjection));
        if(!float.IsFinite(projectionA) || !float.IsFinite(projectionB) || MathF.Abs(projectionB)<.000001f || !float.IsFinite(exposure) || exposure is < .25f or > 4)
            throw new ArgumentException("Particle depth and exposure must be finite and valid.");
        if(!Finite(cameraPosition) || !Finite(directionToLight)) throw new ArgumentException("Particle view position and light must be finite.");
        if(!FiniteBasis(right) || !FiniteBasis(up)) throw new ArgumentException("Particle camera basis must be finite and nonzero.");
        foreach(var particle in particles) particle.Validate();
        if (!particles.IsEmpty) _frames[context.FrameIndex].SetData(particles);
        if (!passOpen) context.BeginParticlePass();
        try
        {
            Span<float> constants = stackalloc float[32];
            MemoryMarshal.Cast<Matrix4x4,float>(MemoryMarshal.CreateReadOnlySpan(ref viewProjection,1)).CopyTo(constants);
            constants[16]=right.X; constants[17]=right.Y; constants[18]=right.Z; constants[19]=cameraPosition.X;
            constants[20]=up.X; constants[21]=up.Y; constants[22]=up.Z; constants[23]=cameraPosition.Y;
            constants[24]=projectionA; constants[25]=projectionB; constants[26]=cameraPosition.Z; constants[27]=directionToLight.X;
            constants[28]=exposure; constants[29]=aces ? 1 : 0; constants[30]=linearOutput ? 1 : 0; constants[31]=directionToLight.Z;
            DrawCalls = 0;
            Use(_pipeline, constants);
            // The given particles lie on the ground or behind everything else, so they come first.
            if (!particles.IsEmpty) Draw(_frames[context.FrameIndex], 0, particles.Length);
            if (cloud.SmokeCount > 0 && _smokePipeline is not null)
            {
                DrawPart(0, cloud.SmokeStart);
                bool half = context.BeginSmoke();
                if (half) Use(_smokePipeline, constants);
                DrawPart(cloud.SmokeStart, cloud.SmokeCount);
                if (half) { DrawCalls++; context.EndSmoke(new(projectionA, projectionB)); Use(_pipeline, constants); }
                int front = cloud.SmokeStart + cloud.SmokeCount;
                DrawPart(front, cloud.Count - front);
                DrawsSmokeSmall = half;
            }
            else { DrawsSmokeSmall = false; DrawPart(0, cloud.Count); }
        }
        finally { if (!passOpen) context.EndParticlePass(); }

        void Use(IGraphicsPipeline pipeline, ReadOnlySpan<float> values)
        {
            context.SetPipeline(pipeline);
            for (int i = 0; i < _sheet.Length; i++) context.SetPixelTexture(i, _sheet[i]);
            context.SetIndexBuffer(_indices, GraphicsIndexFormat.SixteenBit);
            context.SetVertexConstants(values);
        }

        void DrawPart(int start, int count)
        {
            if (count > 0) Draw(cloud.Buffer!, cloud.OffsetInBytes + start * GraphicsParticle.SizeInBytes, count);
        }

        void Draw(IGraphicsBuffer buffer, int offset, int count)
        {
            DrawCalls++;
            context.SetVertexBuffer(buffer, GraphicsParticle.SizeInBytes, offset);
            context.DrawIndexedInstanced(6, count);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        foreach (var frame in _frames) frame.Dispose();
        foreach (var texture in _sheet) texture.Dispose();
        _indices.Dispose(); _smokePipeline?.Dispose(); _pipeline.Dispose(); _disposed = true;
    }
    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    private static bool FiniteBasis(Vector3 value) => Finite(value) && value.LengthSquared() > .000001f;
}
