using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.World;

namespace ForgeLine.Presentation.EffectSubmission;

/// <summary>
/// Picks the lights of one frame from the effects and buildings of the visible snapshot. It keeps no state between
/// frames, so a light cannot outlive what the player is allowed to see.
/// </summary>
internal sealed class LocalLightSubmission
{
    /// <summary>Below this share of the picture height a light is too small to matter.</summary>
    private const float MinimumHeightShare = .006f;
    /// <summary>Lights smaller than the first share stand together with their neighbors. In between they move over gradually.</summary>
    private const float GroupedShare = .012f, SingleShare = .024f;
    private const float GroupMeters = 32;
    /// <summary>A light this much above the first rejected one is at full strength. Closer ones fade.</summary>
    private const float FadeBand = .15f;
    /// <summary>Places on the ground, and lights that may reach one of them. This bounds the work of a pixel.</summary>
    private const int GridSize = 64, LightsPerPlace = 24;
    /// <summary>Lights grow a shadow between these shares of the picture height.</summary>
    private const float ShadowFrom = .03f, ShadowFull = .06f;
    /// <summary>A shadow that only stands for a few frames would look like an error.</summary>
    private const float ShadowLifeSeconds = 1;
    private static readonly Vector3 Fire = new(1, .42f, .12f);
    private static readonly Vector3 Flash = new(1, .68f, .34f);
    private static readonly Vector3 Lamp = new(1, .74f, .42f);
    private static readonly Vector3 Arc = new(.5f, .72f, 1);

    /// <param name="Importance">Rank for a shadow: size in the picture without the flicker. Zero for short flashes.</param>
    private readonly record struct Candidate(GraphicsLocalLight Light, float Importance, float ShadowStrength);

    /// <summary>Far lights that stand together. All sums are weighted with the light that arrives in total.</summary>
    private struct Group
    {
        public int Count;
        public GraphicsLocalLight First;
        public float FirstPart, FirstSpread, Weight, Spread, Radius;
        public Vector3 Position, Squares, Energy;
    }

    private readonly int _capacity, _shadows;
    private readonly float _lampStrength, _exposureShare;
    private Candidate[] _lights = new Candidate[256];
    private float[] _scores = new float[256];
    private readonly Dictionary<(int X, int Z), int> _groupIndices = [];
    private Group[] _groups = new Group[64];
    private readonly byte[] _placeCounts = new byte[GridSize * GridSize];
    private readonly float[] _placeCutoffs = new float[GridSize * GridSize];
    private readonly LocalLightBlockers _blockers = new();
    private int _count;
    private float _placeMeters;
    private Vector2 _placeOrigin;

    internal LocalLightSubmission(GraphicsLocalLightSettings settings, SceneLightingSettings lighting)
    {
        settings.Validate();
        lighting.Validate();
        _capacity = settings.Capacity;
        _shadows = settings.Shadows;
        _lampStrength = LampStrength(lighting);
        _exposureShare = ExposureShare(lighting);
    }

    internal GraphicsLocalLightFrame Frame { get; } = new();

    /// <summary>Lights that were in the picture before the limits applied. A group counts as one.</summary>
    internal int Candidates => _count;

    /// <summary>Lights that this frame draws as a part of a group.</summary>
    internal int Grouped { get; private set; }

    /// <summary>Lamps are off by day, partly on at dusk and fully on at night.</summary>
    internal static float LampStrength(in SceneLightingSettings lighting)
    {
        float light = Luminance(lighting.DirectionalColor) * lighting.DirectionalIntensity * MathF.Max(0, Vector3.Normalize(lighting.DirectionToLight).Y) / MathF.PI +
            Luminance(lighting.AmbientColor) * lighting.AmbientIntensity;
        return 1 - Smooth(.28f, .7f, light);
    }

    /// <summary>
    /// Fires and lamps have the same strength at any time of day. Dark presets raise the exposure, which would make
    /// everything around a fire burn out. An overcast day lowers it a little.
    /// </summary>
    internal static float ExposureShare(in SceneLightingSettings lighting) => MathF.Min(1.2f, SceneLightingSettings.Default.Exposure / lighting.Exposure);

    internal void Prepare(RenderWorld world, RtsCamera camera, int width, int height, float alpha, double visualSeconds, bool steady)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(camera);
        _count = Grouped = 0;
        _groupIndices.Clear();
        CameraMatrices matrices = camera.GetMatrices(width, height);
        Frame.Begin(matrices.ViewProjection);
        if (_capacity == 0 || world.CurrentSnapshot is not { } snapshot) return;
        var frustum = ViewFrustum.FromViewProjection(matrices.ViewProjection);
        double tick = snapshot.Tick.Value + (float.IsFinite(alpha) ? Math.Clamp(alpha, 0, 1) : 0);
        for (int i = 0; i < world.InstanceCount; i++)
        {
            ref readonly InstanceCore core = ref snapshot.GetCore(i);
            if ((core.Visibility & RenderVisibilityMask.World) == 0 ||
                !core.VfxFeature.IsSpecified && !core.Features.Building.IsSpecified && !(_lampStrength > 0 && core.Features.Unit.IsSpecified)) continue;
            // Only vehicles carry their light around.
            RenderInstance instance = core.Features.Unit.IsSpecified ? world.GetInterpolatedInstance(i, alpha) : snapshot.GetInstance(i);
            GraphicsLocalLight light;
            bool lasting = true;
            if (instance.VfxFeature.IsSpecified)
            {
                double age = instance.VfxFeature.SpawnedAtTick > 0 ? Math.Max(0, tick - instance.VfxFeature.SpawnedAtTick) * snapshot.TickDuration.TotalSeconds : 0;
                if (!TryEffect(instance, (float)age, visualSeconds, steady, out light, out lasting)) continue;
            }
            else if (instance.UnitFeature.IsSpecified)
            {
                if (!TryVehicle(instance, out light)) continue;
            }
            else if (!instance.BuildingFeature.IsSpecified || !TryBuilding(instance, visualSeconds, steady, out light)) continue;
            if (!float.IsFinite(light.Position.LengthSquared()) || !IsInPicture(frustum, light)) continue;
            // Similar lights get different ranks, so that a full budget drops some of them instead of dimming all.
            float spread = .75f + .5f * Noise(Id(instance));
            float single = Smooth(GroupedShare, SingleShare, HeightShare(light, camera, matrices));
            if (single < 1) AddToGroup(light, 1 - single, spread);
            if (single > 0) AddCandidate(light with { Color = light.Color * single }, camera, matrices, spread, lasting);
        }
        foreach (ref readonly Group group in _groups.AsSpan(0, _groupIndices.Count))
        {
            if (group.Count > 1) Grouped += group.Count;
            AddCandidate(Combine(group), camera, matrices, group.Count == 1 ? group.FirstSpread : group.Spread / group.Weight, lasting: false);
        }
        if (_count == 0) return;
        Select();
        _blockers.Prepare(world, snapshot, alpha, Frame);
    }

    private static bool IsInPicture(in ViewFrustum frustum, in GraphicsLocalLight light)
    {
        Vector3 extent = new(light.Radius);
        return frustum.Intersects(new AxisAlignedBounds(light.Position - extent, light.Position + extent));
    }

    /// <summary>Radius of a light as a share of the picture height.</summary>
    private static float HeightShare(in GraphicsLocalLight light, RtsCamera camera, in CameraMatrices matrices) =>
        light.Radius * matrices.Projection.M22 / MathF.Max(camera.NearPlane, -Vector3.Transform(light.Position, matrices.View).Z) * .5f;

    /// <summary>Zero when a light only touches the edge of the picture, one when it lies inside.</summary>
    private static float PictureShare(in GraphicsLocalLight light, in CameraMatrices matrices)
    {
        Vector4 place = Vector4.Transform(new Vector4(light.Position, 1), matrices.ViewProjection);
        float distance = MathF.Max(place.W, 0);
        float x = (distance - MathF.Abs(place.X)) / (light.Radius * matrices.Projection.M11), y = (distance - MathF.Abs(place.Y)) / (light.Radius * matrices.Projection.M22);
        return Math.Clamp(1 + MathF.Min(x, y), 0, 1);
    }

    private void AddCandidate(in GraphicsLocalLight light, RtsCamera camera, in CameraMatrices matrices, float spread, bool lasting)
    {
        float share = HeightShare(light, camera, matrices), size = MathF.Min(share, .5f) * spread;
        Vector3 color = light.Color * Smooth(MinimumHeightShare, MinimumHeightShare * 2, share);
        float strength = Luminance(color);
        // A weak light is only left out where nobody can see the step.
        if (strength < .01f) return;
        if (_count == _lights.Length)
        {
            Array.Resize(ref _lights, _count * 2);
            Array.Resize(ref _scores, _count * 2);
        }
        // By day the sun fills the shadow of a fire.
        float shadow = lasting ? _lampStrength * Smooth(ShadowFrom, ShadowFull, share) : 0;
        // At the edge of the picture a light gains its rank gradually, or it would take the shadow of another at once.
        float inside = shadow > 0 ? PictureShare(light, matrices) : 0;
        _lights[_count] = new(light with { Color = color }, size * inside, shadow * MathF.Min(1, inside * 4));
        // Sorted in ascending order, so the most important light comes first.
        _scores[_count++] = -MathF.Sqrt(strength) * size;
    }

    /// <summary>Groups stand on fixed squares of the map, so a moving camera does not shuffle them.</summary>
    private void AddToGroup(in GraphicsLocalLight light, float part, float spread)
    {
        (int X, int Z) place = ((int)MathF.Floor(light.Position.X / GroupMeters), (int)MathF.Floor(light.Position.Z / GroupMeters));
        if (!_groupIndices.TryGetValue(place, out int index))
        {
            index = _groupIndices.Count;
            _groupIndices.Add(place, index);
            if (index == _groups.Length) Array.Resize(ref _groups, index * 2);
            _groups[index] = new() { First = light, FirstPart = part, FirstSpread = spread };
        }
        ref Group group = ref _groups[index];
        // What a light brings to the ground grows with its area.
        Vector3 energy = light.Color * (part * light.Radius * light.Radius);
        float weight = Luminance(energy);
        // Relative to the first light, because the squares of map positions would lose the small distances.
        Vector3 offset = light.Position - group.First.Position;
        group.Count++;
        group.Weight += weight;
        group.Spread += weight * spread;
        group.Radius += weight * light.Radius * light.Radius;
        group.Position += offset * weight;
        group.Squares += offset * offset * weight;
        group.Energy += energy;
    }

    /// <summary>One light that covers the same ground and brings as much light as the whole group.</summary>
    private static GraphicsLocalLight Combine(in Group group)
    {
        if (group.Count == 1 || group.Weight <= 0) return group.First with { Color = group.First.Color * group.FirstPart };
        Vector3 center = group.Position / group.Weight, variance = Vector3.Max(group.Squares / group.Weight - center * center, Vector3.Zero);
        float radius = MathF.Sqrt(group.Radius / group.Weight + 2 * (variance.X + variance.Y + variance.Z));
        return new(group.First.Position + center, radius, group.Energy / (radius * radius));
    }

    private void Select()
    {
        Array.Sort(_scores, _lights, 0, _count);
        int kept = Math.Min(_count, _capacity);
        float cutoff = _count > kept ? -_scores[kept] : 0;
        PreparePlaces(kept);
        // A place holds a number of lights. The next one sets a cutoff, and lights near it fade as a whole, so no edge shows.
        Array.Clear(_placeCounts);
        Array.Clear(_placeCutoffs);
        for (int i = 0; i < kept; i++)
        {
            var (low, high) = Places(_lights[i].Light);
            for (int z = low.Z; z <= high.Z; z++)
            for (int x = low.X; x <= high.X; x++)
            {
                int index = z * GridSize + x;
                if (!Touches(_lights[i].Light, x, z)) continue;
                if (_placeCounts[index] < LightsPerPlace) _placeCounts[index]++;
                else if (_placeCutoffs[index] == 0) _placeCutoffs[index] = -_scores[i];
            }
        }
        // The first light without a shadow sets the limit below which shadows fade.
        Span<float> ranks = stackalloc float[GraphicsLocalLightSettings.MaximumShadows + 1];
        ranks.Clear();
        ranks = ranks[..(_shadows + 1)];
        foreach (ref readonly Candidate candidate in _lights.AsSpan(0, kept))
        {
            float rank = candidate.Importance;
            for (int i = 0; i < ranks.Length; i++) if (rank > ranks[i]) (ranks[i], rank) = (rank, ranks[i]);
        }
        float shadowLimit = ranks[_shadows];
        for (int i = 0; i < kept; i++)
        {
            ref readonly Candidate candidate = ref _lights[i];
            float limit = cutoff;
            var (low, high) = Places(candidate.Light);
            for (int z = low.Z; z <= high.Z; z++)
            for (int x = low.X; x <= high.X; x++)
                if (Touches(candidate.Light, x, z)) limit = MathF.Max(limit, _placeCutoffs[z * GridSize + x]);
            float weight = Above(-_scores[i], limit);
            if (weight <= 0) continue;
            int number = Frame.Add(candidate.Light with { Color = candidate.Light.Color * (weight * _exposureShare) });
            float shadow = candidate.ShadowStrength * Above(candidate.Importance, shadowLimit);
            if (_shadows > 0 && shadow > 0) _blockers.Add(number, shadow);
        }
        static float Above(float score, float limit) => limit <= 0 ? 1 : Math.Clamp((score / limit - 1) / FadeBand, 0, 1);
    }

    /// <summary>The places keep to the map and double in size when the lights need more room.</summary>
    private void PreparePlaces(int kept)
    {
        Vector2 low = new(float.MaxValue), high = new(float.MinValue);
        foreach (ref readonly Candidate candidate in _lights.AsSpan(0, kept))
        {
            Vector2 center = new(candidate.Light.Position.X, candidate.Light.Position.Z);
            low = Vector2.Min(low, center - new Vector2(candidate.Light.Radius));
            high = Vector2.Max(high, center + new Vector2(candidate.Light.Radius));
        }
        float size = MathF.Max(high.X - low.X, high.Y - low.Y);
        for (_placeMeters = 8; _placeMeters * (GridSize - 1) < size; _placeMeters *= 2) { }
        _placeOrigin = new Vector2(MathF.Floor(low.X / _placeMeters), MathF.Floor(low.Y / _placeMeters)) * _placeMeters;
    }

    private ((int X, int Z) Low, (int X, int Z) High) Places(in GraphicsLocalLight light)
    {
        return ((Place(light.Position.X - light.Radius, _placeOrigin.X), Place(light.Position.Z - light.Radius, _placeOrigin.Y)),
            (Place(light.Position.X + light.Radius, _placeOrigin.X), Place(light.Position.Z + light.Radius, _placeOrigin.Y)));
    }

    private int Place(float at, float origin) => (int)Math.Clamp((at - origin) / _placeMeters, 0, GridSize - 1);

    private bool Touches(in GraphicsLocalLight light, int x, int z)
    {
        Vector2 center = new(light.Position.X, light.Position.Z), low = _placeOrigin + new Vector2(x, z) * _placeMeters;
        return Vector2.DistanceSquared(center, Vector2.Clamp(center, low, low + new Vector2(_placeMeters))) <= light.Radius * light.Radius;
    }

    /// <summary>Light of one effect. Bursts fade over their life; fires flicker and burn down with their wreck.</summary>
    /// <param name="lasting">The light stands long enough for a shadow.</param>
    internal static bool TryEffect(in RenderInstance instance, float age, double seconds, bool steady, out GraphicsLocalLight light, out bool lasting)
    {
        light = default;
        lasting = false;
        VfxEffectKind kind = instance.VfxFeature.Kind;
        var (radius, strength, life, color) = kind switch
        {
            VfxEffectKind.MuzzleInfantry => (6f, 3f, .1f, Flash),
            VfxEffectKind.MuzzleMachineGun => (8f, 5f, .1f, Flash),
            VfxEffectKind.MuzzleTankCannon => (22f, 10f, .16f, Flash),
            VfxEffectKind.MuzzleArtillery => (30f, 14f, .22f, Flash),
            VfxEffectKind.ImpactExplosive or VfxEffectKind.ExplosionSmall => (20f, 11f, .4f, Flash),
            VfxEffectKind.ExplosionAirburst => (14f, 6f, .16f, Flash),
            VfxEffectKind.Flares => (24f, 7f, 2.4f, Flash),
            VfxEffectKind.ExplosionMedium => (32f, 17f, .55f, Flash),
            VfxEffectKind.ExplosionVehicle => (38f, 18f, 1.7f, Fire),
            VfxEffectKind.ExplosionAmmunitionSecondary => (42f, 22f, 1.6f, Flash),
            VfxEffectKind.ExplosionBuilding => (56f, 24f, 2.6f, Fire),
            VfxEffectKind.PersistentFire => (18f, 7f, 0f, Fire),
            VfxEffectKind.DestructionPersistentFire => (30f, 10f, 0f, Fire),
            VfxEffectKind.IndustrialWelding => (14f, 5f, 0f, Arc),
            _ => default
        };
        if (radius <= 0) return false;
        lasting = life is 0 or >= ShadowLifeSeconds;
        if (life > 0)
        {
            if (age >= life) return false;
            // A fireball lights its surroundings as brightly as its own pictures glow.
            strength *= ParticleEffectDefinitions.All[(int)kind].HasFireball ? ExplosionSheet.Brightness(age / life) : (1 - age / life) * (1 - age / life);
        }
        else
        {
            if (age > 0) strength *= 1 - Smooth(.6f, 1, age / (PresentationExtractor.WreckFireTicks * .05f));
            strength *= Flicker(instance, seconds, steady, kind == VfxEffectKind.IndustrialWelding ? .5f : .18f);
        }
        float scale = instance.VfxFeature.Continuous ? 1 : ParticleEffectDefinitions.Scale(instance);
        radius *= scale;
        // A light on the ground would only graze it.
        light = new(instance.Transform.Position + Vector3.UnitY * (radius * .14f), radius, color * strength);
        return strength > 0;
    }

    private bool TryBuilding(in RenderInstance instance, double seconds, bool steady, out GraphicsLocalLight light)
    {
        light = default;
        BuildingFeaturePresentationMetadata building = instance.BuildingFeature;
        if (building.IsDestroyed) return false;
        Vector3 size = Vector3.Abs(instance.Transform.Scale);
        bool furnace = building.Building == BuildingIds.Smelter && building.State == BuildingPresentationState.Operational;
        bool lamp = _lampStrength > 0 && building.State is BuildingPresentationState.Operational or BuildingPresentationState.Idle or BuildingPresentationState.Damaged;
        if (!furnace && !lamp) return false;
        // Before the front wall, so that both the wall and the yard are lit.
        Vector3 front = Vector3.Transform(new Vector3(0, 0, size.Z * .5f + 3), instance.Transform.Rotation);
        Vector3 position = instance.Transform.Position + front + Vector3.UnitY * (size.Y * (furnace ? -.1f : .15f));
        light = furnace
            ? new(position, 22, Fire * (6 * Flicker(instance, seconds, steady, .12f)))
            : new(position, Math.Clamp(MathF.Max(size.X, size.Z) * 1.1f, 14, 34), Lamp * (4 * _lampStrength));
        return true;
    }

    /// <summary>A calm crew drives with its lights on. It switches them off together with closing its hatches.</summary>
    private bool TryVehicle(in RenderInstance instance, out GraphicsLocalLight light)
    {
        light = default;
        if (instance.UnitFeature.IsWreck || !instance.MechanicalPose.Vehicle.IsSpecified) return false;
        float strength = _lampStrength * instance.MechanicalPose.Vehicle.Hatch;
        if (strength <= 0) return false;
        Vector3 size = Vector3.Abs(instance.Transform.Scale);
        // The pool of both lamps on the way ahead. It is close enough to light the bow as well.
        Vector3 ahead = Vector3.Transform(new Vector3(0, 0, size.Z * .5f + 2.2f), instance.Transform.Rotation);
        light = new(instance.Transform.Position + ahead + Vector3.UnitY * .4f, 10, Lamp * (5 * strength));
        return true;
    }

    private static float Flicker(in RenderInstance instance, double seconds, bool steady, float amount)
    {
        if (steady) return 1;
        float phase = Noise(Id(instance)) * MathF.Tau;
        float time = (float)(seconds % 1000);
        return 1 - amount * (.5f + .25f * MathF.Sin(time * 9.1f + phase) + .25f * MathF.Sin(time * 15.7f + phase * 2.3f));
    }

    private static ulong Id(in RenderInstance instance) => instance.VfxFeature.EmitterId != 0 ? instance.VfxFeature.EmitterId : instance.Entity.Index;

    private static float Noise(ulong id)
    {
        uint value = unchecked((uint)(id ^ (id >> 32)) * 2654435761U);
        value ^= value >> 15;
        return unchecked(value * 2246822519U) / (float)uint.MaxValue;
    }

    private static float Luminance(Vector3 color) => Vector3.Dot(color, new(.2126f, .7152f, .0722f));

    private static float Smooth(float low, float high, float value)
    {
        float t = Math.Clamp((value - low) / (high - low), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
