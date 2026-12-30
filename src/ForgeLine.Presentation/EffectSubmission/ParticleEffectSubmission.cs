using System.Diagnostics;
using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation.EffectSubmission;

internal sealed class ParticleEffectSubmission
{
    private const int EmitterCapacity = 2048;
    private const int MaximumPass = 4;
    private readonly ParticleSettings _settings;
    private readonly bool[] _available;
    private readonly ParticleBatch[] _batches, _orderedBatches;
    private readonly BatchPlace[] _places;
    private readonly SeenBatch[] _seen;
    private readonly List<int> _largeSmoke = [];
    // The share of the soft particles that is drawn. It follows its goal over some pictures, so that no cloud changes at once.
    private float _softShare = -1;
    private bool _halvesSmoke;
    private GraphicsParticle[] _particles = [];
    private int _expanded = -1;
    private int _batchCount;
    private readonly Candidate[] _candidates = new Candidate[PresentationExtractor.MaximumSnapshotEffects];
    private readonly Progress[] _progress = new Progress[PresentationExtractor.MaximumSnapshotEffects];
    private readonly Vector3[] _groundPositions = new Vector3[EmitterCapacity];
    private readonly ParticleGroundSample[] _groundSamples = new ParticleGroundSample[EmitterCapacity];
    private readonly ParticleGround? _ground;
    private readonly Vector2 _shadowOffset;
    private readonly Vector3 _cloudLight;
    private readonly Dictionary<EffectKey, int> _emitters = new(EmitterCapacity);
    private readonly double[] _starts = new double[EmitterCapacity];
    private readonly ulong[] _cycles = new ulong[EmitterCapacity];
    private readonly bool[] _occupied = new bool[EmitterCapacity];
    private readonly HashSet<EffectKey> _meshFallback = new(128);
    private readonly HashSet<EffectKey> _currentEffects = new(PresentationExtractor.MaximumSnapshotEffects);
    // Authorization covers the complete published bound, before visibility/cost
    // selection. A rank of -1 preserves authorized offscreen emitter continuity.
    private readonly Dictionary<EffectKey, int> _authorized = new(PresentationExtractor.MaximumSnapshotEffects);
    private readonly EffectKey[] _retire = new EffectKey[EmitterCapacity];
    private SimulationSessionId _session;
    private ulong _lastTick;
    private double _time;
    private int _count, _peak;
    private ulong _emitted, _dropped;
    private bool _prepared;

    private readonly float _dust;

    /// <summary>Dry ground throws up more dust behind a vehicle.</summary>
    private float Scale(in RenderInstance instance)
    {
        float scale = ParticleEffectDefinitions.Scale(instance);
        return instance.VfxFeature.Kind == VfxEffectKind.PersistentDust ? MathF.Min(ParticleEffectDefinitions.MaximumScale, scale * _dust) : scale;
    }

    internal ParticleEffectSubmission(ParticleSettings settings, ReadOnlySpan<bool> available, ParticleGround? ground = null,
        Vector3? directionToLight = null, Vector3? cloudLight = null, float dust = 1)
    {
        _dust = dust;
        _cloudLight = cloudLight ?? Vector3.One;
        _ground = ground;
        Vector3 sun = Vector3.Normalize(directionToLight ?? Vector3.UnitY);
        _shadowOffset = new Vector2(-sun.X, -sun.Z) / MathF.Max(.4f, sun.Y);
        settings.Validate();
        _settings = settings;
        _available = new bool[ParticleEffectDefinitions.All.Length];
        if (available.Length != _available.Length) throw new ArgumentException("Effect availability must cover the catalog.", nameof(available));
        if (settings.Capacity > 0) available.CopyTo(_available);
        _batches = new ParticleBatch[settings.BatchCapacity];
        _orderedBatches = new ParticleBatch[settings.BatchCapacity];
        _places = new BatchPlace[settings.BatchCapacity];
        _seen = new SeenBatch[settings.BatchCapacity];
    }

    /// <summary>What the graphics card needs to create the particles of this picture, from the back to the front.</summary>
    internal ReadOnlySpan<ParticleBatch> Batches => _orderedBatches.AsSpan(0, _batchCount);
    /// <summary>Number of particles in all batches.</summary>
    internal int ParticleCount => _count;
    /// <summary>The large soft particles, which can be drawn at half resolution. The ones before them lie behind, the others in front.</summary>
    internal int SmokeStart { get; private set; }
    internal int SmokeCount { get; private set; }
    /// <summary>Whether large smoke may go to half resolution. Captures of evidence and pictures without a linear scene do not have it.</summary>
    internal bool AllowsHalfResolution { get; set; }

    /// <summary>The particles themselves, created by the processor. Only captures and tests ask for them.</summary>
    internal ReadOnlySpan<GraphicsParticle> Particles
    {
        get
        {
            if (_expanded < 0)
            {
                if (_particles.Length < _count) _particles = new GraphicsParticle[BitOperations.RoundUpToPowerOf2((uint)_count)];
                _expanded = ParticleMotion.Expand(Batches, _count, _ground?.Heights, _particles);
            }
            return _particles.AsSpan(0, _expanded);
        }
    }

    internal ParticleVfxDiagnostics Diagnostics { get; private set; }
    internal int RetainedEmitterCount => _emitters.Count;
    internal bool Replaces(in RenderInstance instance) => _prepared && instance.VfxFeature.IsSpecified &&
        (instance.Visibility & RenderVisibilityMask.World) != 0 && _currentEffects.Contains(Key(instance)) && !_meshFallback.Contains(Key(instance));

    internal void Prepare(RenderWorld world, RtsCamera camera, int width, int height, double deltaSeconds, bool paused)
    {
        ArgumentNullException.ThrowIfNull(world);
        Prepare(world.CurrentSnapshot, camera, width, height, deltaSeconds, paused);
    }

    internal void Prepare(PresentationSnapshot? snapshot, RtsCamera camera, int width, int height, double deltaSeconds, bool paused)
    {
        ArgumentNullException.ThrowIfNull(camera);
        if (!double.IsFinite(deltaSeconds) || deltaSeconds < 0) throw new ArgumentOutOfRangeException(nameof(deltaSeconds));
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        long started = Stopwatch.GetTimestamp();
        _count = _batchCount = SmokeStart = SmokeCount = 0;
        _largeSmoke.Clear();
        _expanded = -1;
        _meshFallback.Clear();
        _currentEffects.Clear();
        _authorized.Clear();
        _prepared = true;
        if (snapshot is not null && (snapshot.SessionId != _session || snapshot.Tick.Value < _lastTick))
        {
            _emitters.Clear();
            Array.Clear(_occupied);
            _time = 0;
            _emitted = _dropped = 0;
            _peak = 0;
            _session = snapshot.SessionId;
        }
        if (snapshot is not null) _lastTick = snapshot.Tick.Value;
        if (!paused) _time += Math.Min(deltaSeconds, .1);
        int candidateCount = 0, fallback = 0, suppressed = 0;
        float coverage = 0, least = 0, large = 0;
        Span<int> byType = stackalloc int[6];
        byType.Clear();
        var matrices = camera.GetMatrices(width, height);
        var frustum = ViewFrustum.FromViewProjection(matrices.ViewProjection);
        Vector2 picture = new(1 / matrices.Projection.M11, 1 / matrices.Projection.M22);
        if (snapshot is not null)
        for (int i = 0; i < snapshot.InstanceCount; i++)
        {
            ref readonly InstanceCore core = ref snapshot.GetCore(i);
            if (!core.VfxFeature.IsSpecified || (core.Visibility & RenderVisibilityMask.World) == 0) continue;
            RenderInstance instance = snapshot.GetInstance(i);
            Vector3 position = instance.Transform.Position;
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z) || !instance.Mesh.IsValid || !instance.Material.IsValid)
                continue;
            if (_currentEffects.Count == PresentationExtractor.MaximumSnapshotEffects) { suppressed++; continue; }
            EffectKey key = Key(instance);
            if (!_currentEffects.Add(key)) continue;
            int kind = (int)instance.VfxFeature.Kind;
            ParticleEffectDefinition definition = (uint)kind < ParticleEffectDefinitions.All.Length ? ParticleEffectDefinitions.All[kind] : default;
            float distance = Vector3.Distance(camera.Position, position);
            bool useFallback = (uint)kind >= _available.Length || !_available[kind] || !definition.Supported;
            if (instance.VfxFeature.Kind == VfxEffectKind.SmokeScreen && instance.Transform.Scale.X * ParticleLayer.PuffShare > 16)
                useFallback = true;
            if (!useFallback) _authorized.Add(key, -1);
            if (!float.IsFinite(distance) || definition.MaximumDistance <= 0 || distance > definition.MaximumDistance) continue;
            float reach = useFallback ? MathF.Max(definition.MeshReach, instance.Transform.Scale.Length() * 2) : definition.Reach * Scale(instance);
            if (ParticleEffectDefinitions.HasRibbon(instance.VfxFeature.Kind)) reach = MathF.Max(reach, instance.Transform.Scale.Z);
            if (!float.IsFinite(reach)) continue;
            var bounds = new AxisAlignedBounds(position - new Vector3(reach), position + new Vector3(reach));
            if (!frustum.Intersects(bounds)) continue;
            // Within a priority, what stands closer to the middle of the picture comes first.
            Vector3 seen = Vector3.Transform(position, matrices.View);
            float depth = MathF.Max(camera.NearPlane, -seen.Z);
            float offset = new Vector2(seen.X, seen.Y).Length() / depth;
            if (useFallback)
            {
                _candidates[candidateCount++] = new(key, i, offset, 0, definition.AdmissionPriority, true, default);
                continue;
            }
            _candidates[candidateCount++] = new(key, i, offset, depth, definition.AdmissionPriority, false, new Vector2(seen.X, seen.Y) / depth);
        }

        int retireCount = 0;
        foreach (var pair in _emitters) if (!_authorized.ContainsKey(pair.Key)) _retire[retireCount++] = pair.Key;
        for (int i = 0; i < retireCount; i++) Retire(_retire[i]);
        SortCandidates(_candidates.AsSpan(0, candidateCount));
        for (int i = 0; i < candidateCount; i++)
            if (!_candidates[i].Fallback) _authorized[_candidates[i].Key] = i;

        for (int i = 0; i < candidateCount; i++)
        {
            Candidate candidate = _candidates[i];
            _progress[i] = default;
            VfxFeaturePresentationMetadata feature = snapshot!.GetCore(candidate.InstanceIndex).VfxFeature;
            ulong ticks = feature.SpawnedAtTick > 0 && snapshot.Tick.Value >= feature.SpawnedAtTick
                ? snapshot.Tick.Value - feature.SpawnedAtTick : 0;
            if (candidate.Fallback)
            {
                // Bursts stay published for their longest particle layer; the mesh keeps its own short life.
                if (!feature.Continuous && ticks > 0 && ticks >= VfxPresentationCatalog.Get(feature.Kind).LifetimeTicks) continue;
                if (fallback < _settings.MaximumFallbackEffects || candidate.Key.Kind == VfxEffectKind.SmokeScreen) { _meshFallback.Add(candidate.Key); fallback++; }
                else suppressed++;
                continue;
            }
            bool existing = _emitters.TryGetValue(candidate.Key, out int state);
            double sourceAge = ticks * snapshot.TickDuration.TotalSeconds;
            float elapsed = (float)Math.Max(0, existing ? _time - _starts[state] : sourceAge);
            _progress[i] = new()
            {
                Active = feature.Continuous || elapsed < ParticleEffectDefinitions.All[(int)candidate.Key.Kind].EndSeconds,
                Elapsed = elapsed, SourceAge = sourceAge, State = existing ? state : -1
            };
        }

        // Readable layers of important events come first. Detail layers and background effects share what is left.
        int activeEmitters = 0;
        for (int pass = 0; pass <= MaximumPass; pass++)
        for (int i = 0; i < candidateCount; i++)
        {
            ref Progress progress = ref _progress[i];
            if (!progress.Active) continue;
            Candidate candidate = _candidates[i];
            int tier = pass - candidate.Priority;
            if (tier is < 0 or > 2) continue;
            RenderInstance instance = snapshot!.GetInstance(candidate.InstanceIndex);
            float scale = Scale(instance);
            foreach (ref readonly ParticleLayer layer in ParticleEffectDefinitions.All[(int)candidate.Key.Kind].Layers.AsSpan())
            {
                if (layer.Tier != tier || layer.Extra && _settings.Quality == ParticleQuality.Low) continue;
                bool continuous = instance.VfxFeature.Continuous;
                int count = Count(layer);
                int first = 0, end = count;
                if (!continuous) (first, end) = ActiveRange(layer, count, progress.Elapsed);
                int active = end - first;
                if (active <= 0) continue;
                // Particles drift toward the camera, but a tall column must not count as if it stood right before it.
                float reach = layer.Reach(continuous ? layer.Descriptor.LifetimeSeconds : MathF.Min(progress.Elapsed, layer.Descriptor.LifetimeSeconds)) * scale +
                    instance.VfxFeature.SourceVelocity.Length() * layer.Inherited * layer.Descriptor.LifetimeSeconds;
                float nearest = MathF.Max(camera.NearPlane, candidate.Depth - MathF.Min(reach + 4, candidate.Depth * .5f));
                float pixelsPerMeter = height * matrices.Projection.M22 / nearest * .5f;
                float radius = layer.FillsRadius ? instance.Transform.Scale.X * ParticleLayer.PuffShare : Radius(layer, scale, pixelsPerMeter, height);
                if (layer.Descriptor.Visual == ParticleVisualKind.SmokeBase) radius = instance.Transform.Scale.X;
                if (radius <= 0) continue;
                // What lies outside the picture must not use up the budget of what is inside.
                Vector3 extent = new(reach + radius * 2 + layer.CloudHeightMeters * 2 + (layer.FillsRadius ? instance.Transform.Scale.X : 0));
                if (!frustum.Intersects(new AxisAlignedBounds(instance.Transform.Position - extent, instance.Transform.Position + extent))) continue;
                float area = layer.CoveredArea(first, end, count, progress.Elapsed, continuous);
                float size = MathF.Pow(radius * 2 * pixelsPerMeter, 2) / (width * (float)height);
                // A particle right in front of the camera cannot cover more than the whole picture.
                area *= layer.IsSoft ? MathF.Min(size, 1) * VisiblePart(candidate.Direction, (reach + radius) / candidate.Depth, picture) : size;
                if (ParticleEffectDefinitions.HasRibbon(candidate.Key.Kind)) area *= 64 / radius;
                bool isLarge = layer.IsSoft && radius * pixelsPerMeter >= (layer.Clip is null ? LargePuff : LargePicture);
                progress.Requested = true;
                if (active > _settings.Capacity - _count || _batchCount == _batches.Length ||
                    (layer.IsSoft ? candidate.Key.Kind != VfxEffectKind.SmokeScreen && least + LeastArea(area, count, isLarge) > _settings.MaximumSmokeCoverage : coverage + area > _settings.MaximumScreenCoverage))
                { _dropped += (uint)active; continue; }
                // Dormant cached sources must not block a higher-ranked visible event when the fixed emitter pool is full.
                if (progress.State < 0 && !TryStart(candidate, i, instance, ref progress))
                { _dropped += (uint)active; continue; }
                if (!progress.Drawn) { progress.Drawn = true; activeEmitters++; }
                if (layer.Descriptor.Visual == ParticleVisualKind.SmokeBase) progress.SightCovered = true;
                byType[TypeIndex(layer.Descriptor.Visual)] += active;
                if (layer.IsSoft) least += LeastArea(area, count, isLarge); else coverage += area;
                if (isLarge) { large += area; _largeSmoke.Add(_batchCount); }
                bool lies = layer.Descriptor.Visual is ParticleVisualKind.GroundShadow or ParticleVisualKind.SmokeBase || layer.Clip is { Lies: true };
                _seen[_batchCount] = new(candidate.Direction, (reach + radius * 2) / candidate.Depth, candidate.Depth, layer.IsSoft ? area : 0, isLarge, lies);
                _places[_batchCount] = new(_batchCount, active,
                    layer.Descriptor.Visual is ParticleVisualKind.GroundShadow or ParticleVisualKind.SmokeBase ? float.MaxValue : candidate.Depth);
                _batches[_batchCount++] = Describe(layer, candidate.Key, instance, progress, scale, radius, count, first);
                _count += active;
            }
        }
        for (int i = 0; i < candidateCount; i++)
        {
            if (_progress[i].Requested && (!_progress[i].Drawn || _candidates[i].Key.Kind == VfxEffectKind.SmokeScreen && !_progress[i].SightCovered))
            {
                // Smoke that blocks sight must never be missing from the picture.
                if (_candidates[i].Key.Kind == VfxEffectKind.SmokeScreen) { _meshFallback.Add(_candidates[i].Key); fallback++; }
                else suppressed++;
            }
            if (_progress[i].Drawn && snapshot!.GetCore(_candidates[i].InstanceIndex).VfxFeature.Continuous)
                CountCycles(_candidates[i].Key.Kind, _progress[i]);
        }
        float drawn = ThinSmoke(MathF.Max(_settings.MaximumScreenCoverage - coverage, _settings.MaximumSmokeCoverage), large, deltaSeconds);
        _places.AsSpan(0, _batchCount).Sort();
        int start = 0;
        for (int i = 0; i < _batchCount; i++)
        {
            BatchPlace place = _places[i];
            _orderedBatches[i] = _batches[place.Index];
            _orderedBatches[i].Start = start;
            if (place.Part == 1) SmokeCount += place.Count;
            else if (place.Part == 0) SmokeStart += place.Count;
            start += place.Count;
        }
        _peak = Math.Max(_peak, _count);
        Diagnostics = new(_settings.Quality, _count, _peak, activeEmitters, _settings.Capacity, _emitted, _dropped, fallback,
            0, 0, Stopwatch.GetElapsedTime(started).TotalMilliseconds, coverage + drawn)
        {
            ByType = new(byType[0], byType[1], byType[2], byType[3], byType[4], byType[5]),
            SuppressedEffects = suppressed, SmokeShare = _softShare, HalvesSmoke = _halvesSmoke
        };
    }

    internal void Clear()
    {
        _emitters.Clear();
        _meshFallback.Clear();
        _currentEffects.Clear();
        _authorized.Clear();
        _prepared = false;
        _softShare = -1;
        _halvesSmoke = false;
        _count = _batchCount = SmokeStart = SmokeCount = 0;
        _expanded = -1;
    }

    // Radius in pixels. Smaller particles would show their corners at half resolution. The pictures of the sheet carry more detail than a puff.
    private const float LargePuff = 16, LargePicture = 32;
    // Half resolution costs a pass of its own. It starts and ends at different amounts, so that it does not switch back and forth.
    private const float StartHalving = .25f, EndHalving = .15f;
    private const float SmallestShare = .08f, LowShare = .5f, FewClouds = 5, ShareSpeed = 6;

    /// <summary>Which part of a cloud lies inside the picture. Nobody pays for smoke behind the camera.</summary>
    private static float VisiblePart(Vector2 direction, float reach, Vector2 picture)
    {
        Vector2 size = Vector2.Max(Vector2.Min(direction + new Vector2(reach), picture) - Vector2.Max(direction - new Vector2(reach), -picture), Vector2.Zero);
        return MathF.Max(size.X * size.Y / (4 * reach * reach), .02f);
    }

    /// <summary>What a soft layer fills at the smallest share. Below it, whole layers stay out.</summary>
    private float LeastArea(float area, int count, bool isLarge) => area * MathF.Max(SmallestShare, 1f / count) * (isLarge && AllowsHalfResolution ? .25f : 1);

    /// <summary>
    /// Decides how many of the soft particles are drawn and which of them go to half resolution. Returns the filled area in
    /// pictures, where the area at half resolution counts a quarter.
    /// </summary>
    private float ThinSmoke(float limit, float large, double deltaSeconds)
    {
        _halvesSmoke = AllowsHalfResolution && large > (_halvesSmoke ? EndHalving : StartHalving);
        float goal = 1;
        if (Cost(goal) > limit)
        {
            float low = SmallestShare;
            for (int i = 0; i < 10; i++)
            {
                float middle = (low + goal) * .5f;
                if (Cost(middle) > limit) goal = middle; else low = middle;
            }
            goal = low;
        }
        // A new explosion must not cost too much, so the share falls at once. It grows again over some pictures.
        _softShare = _softShare < goal && _softShare >= 0 ? goal + (_softShare - goal) * MathF.Exp(-ShareSpeed * (float)Math.Min(deltaSeconds, 1)) : goal;
        for (int i = 0; i < _batchCount; i++) if (_seen[i].Area > 0) _batches[i].Thin(ShareOf(i, _softShare));
        if (_halvesSmoke)
            for (int i = 0; i < _batchCount; i++) _places[i] = _places[i] with { Part = PartOf(i) };
        return Cost(_softShare);

        float Cost(float share)
        {
            float cost = 0;
            for (int i = 0; i < _batchCount; i++)
                if (_seen[i].Area > 0)
                    cost += _seen[i].Area * MathF.Max(ShareOf(i, share), 1f / _batches[i].Count) * (_halvesSmoke && _seen[i].Large ? .25f : 1);
            return cost;
        }
    }

    // Low draws half of the clouds of an effect, but a handful of them shows its shape. Smoke that blocks sight stays complete as long as possible.
    private float ShareOf(int batch, float share) => _settings.Quality == ParticleQuality.Low && (_batches[batch].Options & ParticleBatch.FillsRadius) == 0
        ? MathF.Min(share, MathF.Max(LowShare, FewClouds / _batches[batch].Count)) : share;

    /// <summary>Zero behind the large smoke, one for the smoke itself, two in front of it.</summary>
    private int PartOf(int batch)
    {
        ref readonly SeenBatch own = ref _seen[batch];
        if (own.Large) return 1;
        if (own.Lies) return 0;
        foreach (int smoke in _largeSmoke)
        {
            ref readonly SeenBatch cloud = ref _seen[smoke];
            float reach = own.Reach + cloud.Reach;
            if (cloud.Depth < own.Depth && Vector2.DistanceSquared(cloud.Direction, own.Direction) < reach * reach) return 0;
        }
        return 2;
    }

    private int Count(in ParticleLayer layer) => _settings.Quality == ParticleQuality.Low && !layer.IsSoft && layer.Descriptor.Count > 2
        ? Math.Max(2, layer.Descriptor.Count / 2) : layer.Descriptor.Count;

    internal static (int First, int End) ActiveRange(in ParticleLayer layer, int count, float elapsed)
    {
        float since = elapsed - layer.DelaySeconds;
        if (since < 0) return default;
        if (layer.StaggerSeconds <= 0) return since < layer.EndSeconds - layer.DelaySeconds ? (0, count) : default;
        int first = since < layer.Descriptor.LifetimeSeconds ? 0
            : Math.Min(count, (int)((since - layer.Descriptor.LifetimeSeconds) / layer.StaggerSeconds) + 1);
        int end = Math.Clamp((int)(since / layer.StaggerSeconds) + 1, first, count);
        return (first, end);
    }

    private static float Radius(in ParticleLayer layer, float scale, float pixelsPerMeter, int height)
    {
        ParticleEmitterDescriptor descriptor = layer.Descriptor;
        float radius = MathF.Min(layer.Clip is null ? 16 : 26, descriptor.RadiusMeters * scale);
        if (descriptor.Priority == 2 && radius * pixelsPerMeter * 2 < (descriptor.Visual == ParticleVisualKind.Debris ? 1 : 2)) return 0;
        if (descriptor.Visual is ParticleVisualKind.Explosion or ParticleVisualKind.Flash)
            radius = MathF.Max(radius, MathF.Min(16, 3 / pixelsPerMeter));
        float limit = layer.MaximumHeightShare > 0 ? layer.MaximumHeightShare * height : 24;
        return MathF.Min(radius, limit / MathF.Max(.001f, pixelsPerMeter));
    }

    private bool TryStart(in Candidate candidate, int rank, in RenderInstance instance, ref Progress progress)
    {
        if (_emitters.Count == EmitterCapacity && !RetireLowerRanked(rank)) return false;
        int state = Array.IndexOf(_occupied, false);
        _occupied[state] = true;
        _starts[state] = _time - progress.SourceAge;
        _cycles[state] = 0;
        _groundPositions[state] = new(float.NaN);
        _emitters.Add(candidate.Key, state);
        progress.State = state;
        foreach (ref readonly ParticleLayer layer in ParticleEffectDefinitions.All[(int)candidate.Key.Kind].Layers.AsSpan())
            _emitted += (uint)Count(layer);
        return true;
    }

    private void CountCycles(VfxEffectKind kind, in Progress progress)
    {
        ref readonly ParticleLayer layer = ref ParticleEffectDefinitions.All[(int)kind].Layers[0];
        ulong cycles = (ulong)(progress.Elapsed / layer.Descriptor.LifetimeSeconds);
        if (cycles > _cycles[progress.State]) _emitted += (cycles - _cycles[progress.State]) * (uint)Count(layer);
        _cycles[progress.State] = cycles;
    }

    private ParticleBatch Describe(in ParticleLayer layer, EffectKey key, in RenderInstance instance, in Progress progress,
        float scale, float radius, int count, int first)
    {
        ParticleEmitterDescriptor descriptor = layer.Descriptor;
        var batch = new ParticleBatch
        {
            Elapsed = progress.Elapsed, Seed = Seed(key), First = first, Count = count, Radius = radius, Gravity = descriptor.Gravity,
            Life = descriptor.LifetimeSeconds, Speed = descriptor.SpeedMetersPerSecond * scale, Rise = layer.Rise,
            Delay = layer.DelaySeconds, Stagger = layer.StaggerSeconds, Trail = layer.Trail, TrailSeconds = layer.TrailSeconds,
            Drift = layer.Drift * scale + instance.VfxFeature.SourceVelocity * layer.Inherited, Drag = layer.Drag, Kind = (float)descriptor.Visual
        };
        if (ParticleEffectDefinitions.HasRibbon(key.Kind))
        {
            Vector4 color = VfxPresentationCatalog.Get(key.Kind).FallbackTint;
            Vector3 segment = Vector3.Transform(Vector3.UnitZ, instance.Transform.Rotation) * instance.Transform.Scale.Z;
            batch.Origin = instance.Transform.Position - segment * .5f;
            batch.Turn = new(segment, 0);
            batch.Tint = new(_cloudLight * new Vector3(color.X, color.Y, color.Z), color.W);
            batch.Kind = (float)ParticleVisualKind.Ribbon;
            batch.Options = (uint)ParticleLaunch.Segment;
            return batch;
        }
        bool shadow = descriptor.Visual == ParticleVisualKind.GroundShadow;
        bool smokeBase = descriptor.Visual == ParticleVisualKind.SmokeBase;
        Vector3 origin = instance.Transform.Position;
        Vector4 tint = layer.Tint;
        // Smoke, dust and debris do not glow, so at dusk and at night they darken with the scene.
        if (descriptor.Visual is ParticleVisualKind.Smoke or ParticleVisualKind.Dust or ParticleVisualKind.Debris or ParticleVisualKind.Casing or ParticleVisualKind.SmokeBase)
            tint = new(new Vector3(tint.X, tint.Y, tint.Z) * _cloudLight, tint.W);
        Vector3 normal = Vector3.UnitY;
        bool lies = layer.Clip is { Lies: true };
        if ((shadow || lies || smokeBase || layer.GroundGain > 0) && TryGround(progress.State, origin, out ParticleGroundSample ground))
        {
            if (layer.GroundGain > 0) tint = new(ground.Color * layer.GroundGain, tint.W);
            normal = ground.Normal;
            if (shadow || lies || smokeBase) origin.Y = ground.Height;
        }
        if (shadow)
        {
            Vector2 offset = _shadowOffset * layer.CloudHeightMeters;
            // Follow the slope to the place that the sun hides behind the cloud.
            origin += new Vector3(offset.X, -(normal.X * offset.X + normal.Z * offset.Y) / MathF.Max(.3f, normal.Y), offset.Y) + normal * .6f;
        }
        // Fire starts above the ground, so that the surface does not cut the ball in half.
        if (layer.Clip is null && layer.Rise >= 0 && descriptor.Visual is ParticleVisualKind.Explosion || descriptor.Visual == ParticleVisualKind.Flash)
            origin.Y += radius * .6f;
        batch.Origin = origin;
        batch.Tint = tint;
        bool lying = shadow || lies || smokeBase;
        Quaternion rotation = instance.Transform.Rotation;
        batch.Turn = lying ? new(normal, 0) : new(rotation.X, rotation.Y, rotation.Z, rotation.W);
        batch.Options = (uint)(lying ? ParticleLaunch.Lying : layer.Launch);
        if (instance.VfxFeature.Continuous) batch.Options |= ParticleBatch.Continuous;
        if (layer.Lands) batch.Options |= ParticleBatch.Lands;
        if (layer.FillsRadius)
        {
            batch.Options |= ParticleBatch.FillsRadius;
            batch.CloudRadius = instance.Transform.Scale.X;
            batch.Kind = (float)ParticleVisualKind.SmokeScreen;
        }
        if (layer.Clip is { } clip)
        {
            batch.Options |= ParticleBatch.HasPictures;
            batch.Look = unchecked((uint)key.Id + key.Generation);
            (batch.Kind, batch.KindStep, batch.Variants, batch.LargestTurn) = (clip.KindOf(0), clip.FrameCount, clip.Variants, clip.Turn);
        }
        return batch;
    }

    private bool TryGround(int state, Vector3 position, out ParticleGroundSample sample)
    {
        sample = default;
        if (_ground is null) return false;
        // Moving sources take the color of new ground every few meters.
        if (!(Vector3.DistanceSquared(_groundPositions[state], position) <= 16))
        {
            if (!_ground.TrySample(position, out sample)) return false;
            _groundPositions[state] = position;
            _groundSamples[state] = sample;
        }
        sample = _groundSamples[state];
        return true;
    }

    private static int TypeIndex(ParticleVisualKind visual) => visual switch
    {
        ParticleVisualKind.Flash => (int)ParticleVisualKind.Explosion,
        ParticleVisualKind.Debris or ParticleVisualKind.Casing or ParticleVisualKind.Ribbon => (int)ParticleVisualKind.Dust,
        ParticleVisualKind.GroundShadow or ParticleVisualKind.SmokeBase => (int)ParticleVisualKind.Smoke,
        _ => (int)visual
    };

    private bool RetireLowerRanked(int currentRank)
    {
        EffectKey victim = default;
        int worstRank = currentRank;
        foreach (var pair in _emitters)
        {
            int rank = _authorized[pair.Key];
            // Never evict a source that this deterministic pass has already admitted.
            if (rank >= 0 && _progress[rank].Drawn) continue;
            if (rank < 0) rank = int.MaxValue;
            if (rank > worstRank || (rank == worstRank && CompareKeys(pair.Key, victim) > 0))
            {
                victim = pair.Key;
                worstRank = rank;
            }
        }
        if (worstRank <= currentRank) return false;
        Retire(victim);
        return true;
    }

    private void Retire(EffectKey key)
    {
        _occupied[_emitters[key]] = false;
        _emitters.Remove(key);
    }

    private static EffectKey Key(in RenderInstance instance) => new(instance.VfxFeature.EmitterId != 0 ? instance.VfxFeature.EmitterId :
        ((ulong)instance.Entity.Generation << 32) | instance.Entity.Index, instance.VfxFeature.EmitterGeneration, instance.VfxFeature.Kind);

    /// <summary>The start value of an effect. Every particle mixes its number into it.</summary>
    private static uint Seed(EffectKey key) =>
        unchecked((uint)key.Id ^ (uint)(key.Id >> 32) ^ key.Generation * 747796405U ^ (uint)key.Kind * 2891336453U);

    private static int CompareKeys(EffectKey a, EffectKey b)
    {
        int order = a.Id.CompareTo(b.Id);
        if (order != 0) return order;
        order = a.Generation.CompareTo(b.Generation);
        return order != 0 ? order : a.Kind.CompareTo(b.Kind);
    }

    private static int CompareCandidates(in Candidate a, in Candidate b)
    {
        int order = a.Priority.CompareTo(b.Priority);
        if (order != 0) return order;
        order = a.Offset.CompareTo(b.Offset);
        return order != 0 ? order : CompareKeys(a.Key, b.Key);
    }

    private static void SortCandidates(Span<Candidate> values)
    {
        for (int root = values.Length / 2 - 1; root >= 0; root--) SiftCandidates(values, root);
        for (int end = values.Length - 1; end > 0; end--)
        {
            (values[0], values[end]) = (values[end], values[0]);
            SiftCandidates(values[..end], 0);
        }
    }

    private static void SiftCandidates(Span<Candidate> values, int root)
    {
        while (root * 2 + 1 < values.Length)
        {
            int child = root * 2 + 1;
            if (child + 1 < values.Length && CompareCandidates(values[child], values[child + 1]) < 0) child++;
            if (CompareCandidates(values[root], values[child]) >= 0) return;
            (values[root], values[child]) = (values[child], values[root]);
            root = child;
        }
    }

    private readonly record struct EffectKey(ulong Id, uint Generation, VfxEffectKind Kind);
    /// <summary>Where the middle of a batch is seen, how far it reaches from there, and how it takes part in the smoke.</summary>
    private readonly record struct SeenBatch(Vector2 Direction, float Reach, float Depth, float Area, bool Large, bool Lies);
    private readonly record struct BatchPlace(int Index, int Count, float Depth, int Part = 0) : IComparable<BatchPlace>
    {
        public int CompareTo(BatchPlace other)
        {
            if (Part != other.Part) return Part.CompareTo(other.Part);
            int depth = other.Depth.CompareTo(Depth);
            return depth != 0 ? depth : Index.CompareTo(other.Index);
        }
    }
    private readonly record struct Candidate(EffectKey Key, int InstanceIndex, float Offset, float Depth,
        int Priority, bool Fallback, Vector2 Direction);

    private struct Progress
    {
        internal bool Active, Requested, Drawn, SightCovered;
        internal float Elapsed;
        internal double SourceAge;
        internal int State;
    }
}
