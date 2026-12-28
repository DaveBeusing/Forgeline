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
    private const int CandidateCapacity = 1024;
    /// <summary>Below this share of the picture height a light is too small to matter.</summary>
    private const float MinimumHeightShare = .006f;
    /// <summary>A light this much above the first rejected one is at full strength. Closer ones fade.</summary>
    private const float FadeBand = .15f;
    private static readonly Vector3 Fire = new(1, .42f, .12f);
    private static readonly Vector3 Flash = new(1, .68f, .34f);
    private static readonly Vector3 Lamp = new(1, .74f, .42f);
    private static readonly Vector3 Arc = new(.5f, .72f, 1);
    private readonly int _capacity;
    private readonly float _lampStrength, _exposureShare;
    private readonly GraphicsLocalLight[] _lights = new GraphicsLocalLight[CandidateCapacity];
    private readonly float[] _scores = new float[CandidateCapacity];
    private readonly byte[] _cellCounts = new byte[GraphicsLocalLightSettings.GridSize * GraphicsLocalLightSettings.GridSize];
    private readonly float[] _cellCutoffs = new float[GraphicsLocalLightSettings.GridSize * GraphicsLocalLightSettings.GridSize];
    private int _count;

    internal LocalLightSubmission(GraphicsLocalLightSettings settings, SceneLightingSettings lighting)
    {
        settings.Validate();
        lighting.Validate();
        _capacity = settings.Capacity;
        _lampStrength = LampStrength(lighting);
        _exposureShare = ExposureShare(lighting);
    }

    internal GraphicsLocalLightFrame Frame { get; } = new();

    /// <summary>Lights that were in the picture before the limits applied.</summary>
    internal int Candidates => _count;

    /// <summary>Lamps are off by day, partly on at dusk and fully on at night.</summary>
    internal static float LampStrength(in SceneLightingSettings lighting)
    {
        float light = Luminance(lighting.DirectionalColor) * lighting.DirectionalIntensity * MathF.Max(0, Vector3.Normalize(lighting.DirectionToLight).Y) / MathF.PI +
            Luminance(lighting.AmbientColor) * lighting.AmbientIntensity;
        return 1 - Smooth(.28f, .7f, light);
    }

    /// <summary>
    /// Fires and lamps have the same strength at any time of day. Dark presets raise the exposure, which would make
    /// everything around a fire burn out.
    /// </summary>
    internal static float ExposureShare(in SceneLightingSettings lighting) => MathF.Min(1, SceneLightingSettings.Default.Exposure / lighting.Exposure);

    internal void Prepare(RenderWorld world, RtsCamera camera, int width, int height, float alpha, double visualSeconds, bool steady)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(camera);
        _count = 0;
        Frame.Begin(Vector2.Zero, 1);
        if (_capacity == 0 || world.CurrentSnapshot is not { } snapshot) return;
        CameraMatrices matrices = camera.GetMatrices(width, height);
        var frustum = ViewFrustum.FromViewProjection(matrices.ViewProjection);
        double tick = snapshot.Tick.Value + (float.IsFinite(alpha) ? Math.Clamp(alpha, 0, 1) : 0);
        for (int i = 0; i < world.InstanceCount && _count < CandidateCapacity; i++)
        {
            ref readonly InstanceCore core = ref snapshot.GetCore(i);
            if ((core.Visibility & RenderVisibilityMask.World) == 0 ||
                !core.VfxFeature.IsSpecified && !core.Features.Building.IsSpecified) continue;
            RenderInstance instance = snapshot.GetInstance(i);
            GraphicsLocalLight light;
            if (instance.VfxFeature.IsSpecified)
            {
                double age = instance.VfxFeature.SpawnedAtTick > 0 ? Math.Max(0, tick - instance.VfxFeature.SpawnedAtTick) * snapshot.TickDuration.TotalSeconds : 0;
                if (!TryEffect(instance, (float)age, visualSeconds, steady, out light)) continue;
            }
            else if (!instance.BuildingFeature.IsSpecified || !TryBuilding(instance, visualSeconds, steady, out light)) continue;
            Vector3 extent = new(light.Radius);
            if (!float.IsFinite(light.Position.LengthSquared()) || !frustum.Intersects(new AxisAlignedBounds(light.Position - extent, light.Position + extent))) continue;
            float depth = MathF.Max(camera.NearPlane, -Vector3.Transform(light.Position, matrices.View).Z);
            float share = light.Radius * matrices.Projection.M22 / depth * .5f;
            float strength = Luminance(light.Color) * Smooth(MinimumHeightShare, MinimumHeightShare * 2, share);
            if (strength < .01f) continue;
            // Similar lights get different ranks, so that a full budget drops some of them instead of dimming all.
            float spread = .75f + .5f * Noise(Id(instance));
            _lights[_count] = light with { Color = light.Color * Smooth(MinimumHeightShare, MinimumHeightShare * 2, share) };
            // Sorted in ascending order, so the most important light comes first.
            _scores[_count++] = -MathF.Sqrt(strength) * MathF.Min(share, .5f) * spread;
        }
        if (_count > 0) Select();
    }

    private void Select()
    {
        Array.Sort(_scores, _lights, 0, _count);
        int kept = Math.Min(_count, _capacity);
        float cutoff = _count > kept ? -_scores[kept] : 0;
        Vector2 low = new(float.MaxValue), high = new(float.MinValue);
        foreach (ref readonly GraphicsLocalLight light in _lights.AsSpan(0, kept))
        {
            Vector2 center = new(light.Position.X, light.Position.Z);
            low = Vector2.Min(low, center - new Vector2(light.Radius));
            high = Vector2.Max(high, center + new Vector2(light.Radius));
        }
        float cell = MathF.Max(1, MathF.Max(high.X - low.X, high.Y - low.Y) / GraphicsLocalLightSettings.GridSize * 1.001f);
        Frame.Begin(low, cell);
        // A cell holds eight lights. The next one sets a cutoff, and lights near it fade as a whole, so no cell edge shows.
        Array.Clear(_cellCounts);
        Array.Clear(_cellCutoffs);
        for (int i = 0; i < kept; i++)
        {
            var (minimum, maximum) = Frame.Range(_lights[i]);
            for (int z = minimum.Z; z <= maximum.Z; z++)
            for (int x = minimum.X; x <= maximum.X; x++)
            {
                if (!Frame.Touches(_lights[i], x, z)) continue;
                int index = z * GraphicsLocalLightSettings.GridSize + x;
                if (_cellCounts[index] < GraphicsLocalLightSettings.LightsPerCell) _cellCounts[index]++;
                else if (_cellCutoffs[index] == 0) _cellCutoffs[index] = -_scores[i];
            }
        }
        for (int i = 0; i < kept; i++)
        {
            float limit = cutoff;
            var (minimum, maximum) = Frame.Range(_lights[i]);
            for (int z = minimum.Z; z <= maximum.Z; z++)
            for (int x = minimum.X; x <= maximum.X; x++)
                if (Frame.Touches(_lights[i], x, z)) limit = MathF.Max(limit, _cellCutoffs[z * GraphicsLocalLightSettings.GridSize + x]);
            float weight = limit <= 0 ? 1 : Math.Clamp((-_scores[i] / limit - 1) / FadeBand, 0, 1);
            if (weight > 0) Frame.Add(_lights[i] with { Color = _lights[i].Color * (weight * _exposureShare) });
        }
    }

    /// <summary>Light of one effect. Bursts fade over their life; fires flicker and burn down with their wreck.</summary>
    internal static bool TryEffect(in RenderInstance instance, float age, double seconds, bool steady, out GraphicsLocalLight light)
    {
        light = default;
        VfxEffectKind kind = instance.VfxFeature.Kind;
        var (radius, strength, life, color) = kind switch
        {
            VfxEffectKind.MuzzleInfantry => (6f, 3f, .1f, Flash),
            VfxEffectKind.MuzzleMachineGun => (8f, 5f, .1f, Flash),
            VfxEffectKind.MuzzleTankCannon => (22f, 10f, .16f, Flash),
            VfxEffectKind.MuzzleArtillery => (30f, 14f, .22f, Flash),
            VfxEffectKind.ImpactExplosive or VfxEffectKind.ExplosionSmall => (20f, 11f, .4f, Flash),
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
