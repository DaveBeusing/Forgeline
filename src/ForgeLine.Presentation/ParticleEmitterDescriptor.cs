namespace ForgeLine.Presentation;

public enum ParticleQuality { Disabled, Low, Medium, High, Ultra }
public enum ParticleVisualKind { Smoke, Dust, Spark, Explosion, Fire, Muzzle, Flash, Debris, GroundShadow, Ribbon = 11, SmokeScreen = 12, SmokeBase = 13, Casing = 14, RotorDisc = 15 }

public readonly record struct ParticleEmitterDescriptor(int Version, VfxEffectKind Effect, string MeshAssetId,
    string MaterialAssetId, ParticleVisualKind Visual, int Count, float LifetimeSeconds, float RadiusMeters,
    float SpeedMetersPerSecond, float Gravity, int Priority)
{
    public void Validate()
    {
        if (Version != 1 || !Enum.IsDefined(Visual) || Count is < 1 or > 32 || Priority is < 0 or > 2)
            throw new ArgumentException("Unsupported particle descriptor version or budget.");
        VfxPresentationDefinition source = VfxPresentationCatalog.Get(Effect);
        if (source.MeshAssetId != MeshAssetId || source.MaterialAssetId != MaterialAssetId)
            throw new ArgumentException("Particle descriptors must retain the existing effect asset identity.");
        if (!float.IsFinite(LifetimeSeconds) || LifetimeSeconds is < .05f or > 15 ||
            !float.IsFinite(RadiusMeters) || RadiusMeters is <= 0 or > 16 ||
            !float.IsFinite(SpeedMetersPerSecond) || SpeedMetersPerSecond is < 0 or > 40 ||
            !float.IsFinite(Gravity) || MathF.Abs(Gravity) > 20)
            throw new ArgumentException("Particle motion parameters exceed the visual budget.");
    }

    public static bool TryResolve(VfxEffectKind effect, out ParticleEmitterDescriptor descriptor)
    {
        descriptor = default;
        if (!VfxPresentationCatalog.TryGet(effect, out var source)) return false;
        ParticleVisualKind visual;
        switch (source.MaterialAssetId)
        {
            case "material.vfx.smoke" or "material.vfx.smoke_screen": visual = ParticleVisualKind.Smoke; break;
            case "material.vfx.projectile" when EffectSubmission.ParticleEffectDefinitions.HasRibbon(effect):
                visual = ParticleVisualKind.Dust; break;
            case "material.vfx.dust": case "material.vfx.impact.dirt": visual = ParticleVisualKind.Dust; break;
            case "material.vfx.spark": case "material.vfx.impact.metal": visual = ParticleVisualKind.Spark; break;
            case "material.vfx.explosion": visual = ParticleVisualKind.Explosion; break;
            case "material.vfx.fire": visual = ParticleVisualKind.Fire; break;
            case "material.vfx.muzzle":
                visual = ParticleVisualKind.Muzzle; break;
            default: return false;
        }
        float radius = Math.Clamp(source.BaseScale.Length() * .22f, .18f, 3);
        (float life, float speed, float gravity) = visual switch
        {
            ParticleVisualKind.Smoke => (2.8f, 1.2f, .3f),
            ParticleVisualKind.Dust => (1.5f, 1.4f, .05f),
            ParticleVisualKind.Spark => (.45f, 7f, -9.8f),
            ParticleVisualKind.Fire => (1.2f, 1.8f, .2f),
            ParticleVisualKind.Muzzle => (.15f, 12f, 0f),
            _ => (.6f, 4f, .3f)
        };
        descriptor = new(1, effect, source.MeshAssetId, source.MaterialAssetId, visual,
            visual == ParticleVisualKind.Explosion ? 16 : 8, life, radius, speed, gravity,
            visual is ParticleVisualKind.Explosion or ParticleVisualKind.Muzzle ? 0 : visual == ParticleVisualKind.Spark ? 2 : 1);
        if (effect == VfxEffectKind.IndustrialSteam)
            descriptor = descriptor with { Count = 6, LifetimeSeconds = 1.8f, RadiusMeters = .35f, SpeedMetersPerSecond = .8f };
        else if (effect == VfxEffectKind.IndustrialWelding)
            descriptor = descriptor with { Count = 6, LifetimeSeconds = .3f, RadiusMeters = .12f, SpeedMetersPerSecond = 4 };
        else if (effect == VfxEffectKind.EjectedCasing)
            descriptor = descriptor with { Visual = ParticleVisualKind.Casing, Count = 2, LifetimeSeconds = 1.3f, RadiusMeters = .045f, SpeedMetersPerSecond = 2.8f, Gravity = -9.8f, Priority = 2 };
        else if (EffectSubmission.ParticleEffectDefinitions.HasRibbon(effect))
            descriptor = descriptor with { Count = 1, LifetimeSeconds = 3, RadiusMeters = source.BaseScale.X, SpeedMetersPerSecond = 0, Gravity = 0 };
        return true;
    }
}

public readonly record struct ParticleSettings(ParticleQuality Quality)
{
    public static ParticleSettings Default => new(ParticleQuality.Medium);
    /// <summary>Particles that can live at once.</summary>
    public int Capacity => Quality switch
    { ParticleQuality.Low => 16_384, ParticleQuality.Medium => 65_536, ParticleQuality.High => 131_072, ParticleQuality.Ultra => 262_144, _ => 0 };
    /// <summary>Layers of effects that can be in the picture at once. The processor describes each of them once per picture.</summary>
    public int BatchCapacity => Math.Min(8192, Capacity / 4);
    /// <summary>Lasting craters and scorch marks drawn at once.</summary>
    public int GroundMarkCapacity => Quality switch { ParticleQuality.Low => 512, ParticleQuality.Medium => 2048, ParticleQuality.High or ParticleQuality.Ultra => 4096, _ => 0 };
    public int MaximumFallbackEffects => Quality switch { ParticleQuality.Low => 32, ParticleQuality.Medium => 64, ParticleQuality.High or ParticleQuality.Ultra => 128, _ => 128 };
    public float MaximumScreenCoverage => Quality switch { ParticleQuality.Low => .5f, ParticleQuality.Medium => 1, ParticleQuality.High or ParticleQuality.Ultra => 2, _ => 0 };
    /// <summary>What soft particles may fill in addition. At half resolution one picture is enough for four layers of smoke.</summary>
    public float MaximumSmokeCoverage => MathF.Max(MaximumScreenCoverage / 2, 1);
    public void Validate() { if (!Enum.IsDefined(Quality)) throw new ArgumentOutOfRangeException(nameof(Quality)); }
}
