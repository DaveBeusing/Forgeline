using System.Numerics;
using System.Diagnostics;
using ForgeLine.Assets;
using ForgeLine.Graphics;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public readonly record struct ParticleVfxDiagnostics(ParticleQuality Quality, int ActiveParticles, int PeakParticles,
    int ActiveEmitters, int Capacity, ulong EmittedParticles, ulong DroppedParticles, int FallbackEffects,
    int DrawCalls, long BufferBytes, double PreparationCpuMilliseconds, float ScreenCoverage)
{
    public ParticleTypeCounts ByType { get; init; }
    public int SuppressedEffects { get; init; }
    public int GroundMarks { get; init; }
    /// <summary>Share of the soft particles that is drawn. The drawn ones are denser in return.</summary>
    public float SmokeShare { get; init; }
    /// <summary>Large smoke is drawn at half resolution.</summary>
    public bool HalvesSmoke { get; init; }
}

public readonly record struct ParticleTypeCounts(int Smoke, int Dust, int Sparks, int Blast, int Fire, int Muzzle);

public sealed class ParticleVfxRenderer : IDisposable
{
    private readonly ParticleSettings _settings;
    private readonly SceneLightingSettings _lighting;
    private readonly GpuParticleRenderer? _renderer;
    private readonly ParticleEffectSubmission _submission;
    private readonly GroundMarkSubmission _groundMarks;
    private readonly ParticleClouds? _clouds;
    private readonly ClimateAir? _air;
    private readonly Vehicles.Downwash? _downwash;
    private readonly DownwashDust? _downwashDust;
    private readonly RotorDiscs? _rotors;
    private double _clock;
    private GraphicsParticle[] _first = [];
    private int _firstCount;
    private readonly bool _linearOutput;
    private readonly IGraphicsDevice _graphics;
    private bool _disposed;
    private readonly SettlementBuildingTransitions _settlementEffects = new();

    public ParticleVfxRenderer(IGraphicsDevice graphics, RuntimeAssetCatalog? catalog, ParticleSettings? settings = null,
        SceneLightingSettings? lighting = null, TerrainWorld? terrain = null, TerrainPresentationProfile? terrainMaterials = null,
        TextureDetailQuality textureDetail = TextureDetailQuality.Full)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        _graphics = graphics;
        _settings = settings ?? ParticleSettings.Default; _settings.Validate();
        _lighting = lighting ?? SceneLightingSettings.Default; _lighting.Validate();
        _linearOutput = graphics.SceneOutput.Enabled;
        var available = new bool[ParticleEffectDefinitions.All.Length];
        if (_settings.Capacity == 0 || !graphics.SupportsParticleRendering || catalog is null)
        {
            if (graphics.SupportsParticleRendering && !graphics.SceneReflections) graphics.ConfigureParticleDepth(false);
            _submission = new(_settings, available);
            _groundMarks = new(0, 0, null);
            return;
        }
        GraphicsTextureData[]? sheet = ExplosionSheet.Load(catalog, textureDetail);
        foreach (var definition in VfxPresentationCatalog.All)
        {
            if (sheet is null && ParticleEffectDefinitions.All[(int)definition.Kind].Layers.Any(static layer => layer.Clip is not null)) continue;
            if (!ParticleEmitterDescriptor.TryResolve(definition.Kind, out var descriptor)) continue;
            descriptor.Validate();
            available[(int)definition.Kind] = catalog.TryGet(AssetId.Parse(descriptor.MeshAssetId), out var mesh) && mesh?.Type == RuntimeAssetType.Mesh &&
                catalog.TryGet(AssetId.Parse(descriptor.MaterialAssetId), out var material) && material?.Type == RuntimeAssetType.Material;
            if (available[(int)definition.Kind])
            {
                try
                {
                    _ = RuntimeMeshData.FromPayload(catalog.Read(AssetId.Parse(descriptor.MeshAssetId)).Payload);
                    _ = RuntimeMaterialData.FromPayload(catalog.Read(AssetId.Parse(descriptor.MaterialAssetId)).Payload);
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or System.Text.Json.JsonException or ArgumentException)
                {
                    available[(int)definition.Kind] = false;
                }
            }
        }
        ParticleGround? ground = terrain is null ? null : new(terrain, terrainMaterials ?? TerrainPresentationProfile.CreateCentralDivide(catalog), _lighting);
        _submission = new(_settings, available, ground, _lighting.DirectionToLight, MatchDaylightPresets.CloudLight(_lighting), BiomeLook.Of(graphics).RisingDust);
        // With marks in the materials of the ground there is nothing left to draw here.
        int marks = graphics.LocalLights.Marks > 0 ? 0 : _settings.GroundMarkCapacity;
        _groundMarks = new(marks, _settings.MaximumScreenCoverage, ground);
        if (!available.Contains(true)) return;
        _clouds = new(graphics, _settings.Capacity, ground?.Heights);
        bool leaves = BiomeLook.Of(graphics).Leaves;
        int air = ClimateAir.CapacityOf(_settings.Quality, _lighting, leaves);
        if (air > 0) _air = new(_settings.Quality, _lighting, leaves);
        int blown = ground is null ? 0 : DownwashDust.CapacityOf(_settings.Quality);
        if (blown > 0) (_downwash, _downwashDust) = (new(terrain), new(_settings.Quality, ground));
        _rotors = new(_settings.Quality, ground);
        _first = new GraphicsParticle[Math.Max(1, marks + air + blown + RotorDiscs.CapacityOf(_settings.Quality))];
        try { _renderer = new(graphics, _first.Length, sheet); }
        catch { _clouds.Dispose(); throw; }
    }

    internal ReadOnlySpan<GraphicsParticle> Particles => _submission.Particles;
    internal ParticleClouds? Clouds => _clouds;
    /// <summary>Tests decide with it whether large smoke goes to half resolution.</summary>
    internal bool? HalvesSmoke { get; set; }
    internal bool DrawsSmokeSmall => _renderer?.DrawsSmokeSmall == true;
    public ParticleVfxDiagnostics Diagnostics { get; private set; }
    public int MaximumMeshFallbackEffects => _settings.MaximumFallbackEffects;
    /// <summary>Changes with every <see cref="Prepare"/>, so that a choice made from <see cref="Replaces"/> can be recognized as outdated.</summary>
    internal ulong Revision { get; private set; }
    public bool Replaces(in RenderInstance instance) => _submission.Replaces(instance);

    public void Prepare(RenderWorld world, RtsCamera camera, int width, int height, double deltaSeconds, bool paused = false, float share = 1)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long started = Stopwatch.GetTimestamp();
        Revision++;
        PresentationSnapshot? effectSnapshot = world.CurrentSnapshot;
        if (world.CurrentSnapshot is { } snapshot)
        {
            _settlementEffects.Prepare(snapshot, camera.Position, _settings.Capacity > 0);
            RenderInstance[] effects = _settlementEffects.CaptureParticleEffects(snapshot, _settings.Quality == ParticleQuality.Low);
            if (effects.Length > 0)
            {
                // This small header owns no copied scenery, intelligence or live simulation reference.
                effectSnapshot = new(snapshot.Tick, snapshot.TickDuration, snapshot.SimulationEntityCount,
                    RenderInstanceList.WithOverlay(snapshot.Instances, effects), sessionId: snapshot.SessionId);
            }
        }
        else _settlementEffects.Clear();
        _submission.AllowsHalfResolution = HalvesSmoke ?? _linearOutput && _graphics.MayUseEarlierFrames;
        _submission.Prepare(effectSnapshot, camera, width, height, deltaSeconds, paused);
        _groundMarks.Prepare(world.CurrentSnapshot?.GroundMarks, camera, width, height);
        // Marks lie on the ground, so they blend before the snow and every cloud above them.
        _air?.Prepare(world.CurrentSnapshot, camera, paused ? 0 : deltaSeconds);
        ReadOnlySpan<GraphicsParticle> falling = _air is null ? default : _air.Particles;
        if (!paused) _clock += deltaSeconds;
        _downwashDust?.Prepare(_downwash!.Update(world.CurrentSnapshot, camera.Target, _clock), paused ? 0 : deltaSeconds);
        ReadOnlySpan<GraphicsParticle> blown = _downwashDust is null ? default : _downwashDust.Particles;
        _firstCount = 0;
        if (_renderer is not null)
        {
            _groundMarks.Marks.CopyTo(_first);
            blown.CopyTo(_first.AsSpan(_groundMarks.Marks.Length));
            falling.CopyTo(_first.AsSpan(_groundMarks.Marks.Length + blown.Length));
            _firstCount = _groundMarks.Marks.Length + blown.Length + falling.Length;
            _rotors!.Prepare(world, camera, width, height, share);
            _rotors.Particles.CopyTo(_first.AsSpan(_firstCount));
            _firstCount += _rotors.Particles.Length;
        }
        Diagnostics = _submission.Diagnostics with { BufferBytes = (_renderer?.BufferBytes ?? 0) + (_clouds?.BufferBytes ?? 0), GroundMarks = _groundMarks.Marks.Length,
            PreparationCpuMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds };
    }

    /// <param name="passOpen">Water has already opened the submission for readers of the scene depth. Its owner also ends it.</param>
    public void Render(IGraphicsCommandContext context, RtsCamera camera, bool passOpen = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_renderer is null || _firstCount + _submission.ParticleCount == 0) return;
        GraphicsParticleCloud cloud = _clouds!.Create(context, _submission);
        CameraMatrices matrices = camera.GetMatrices(context.Width, context.Height);
        Matrix4x4.Invert(matrices.View, out var inverse);
        _renderer.Render(context, _first.AsSpan(0, _firstCount), matrices.ViewProjection, new(inverse.M11, inverse.M12, inverse.M13),
            new(inverse.M21, inverse.M22, inverse.M23), -matrices.Projection.M33, matrices.Projection.M43,
            _lighting.Exposure, _lighting.ToneMapping == SceneToneMappingMode.AcesFitted, _linearOutput,
            camera.Position, Vector3.Normalize(_lighting.DirectionToLight), passOpen, cloud);
        Diagnostics = Diagnostics with { DrawCalls = _renderer.DrawCalls };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _renderer?.Dispose();
        _clouds?.Dispose();
        _submission.Clear();
        _settlementEffects.Clear();
        _disposed = true;
    }
}
