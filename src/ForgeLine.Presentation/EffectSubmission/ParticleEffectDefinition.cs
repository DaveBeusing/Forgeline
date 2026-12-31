using System.Numerics;

namespace ForgeLine.Presentation.EffectSubmission;

internal readonly record struct ParticleEffectDefinition(ParticleEmitterDescriptor Descriptor, ParticleLayer[] Layers,
    float EndSeconds, float Reach, float MeshReach, float BaseScale, float MaximumDistance, int AdmissionPriority, bool Supported)
{
    internal bool HasFireball { get; } = Layers?.Any(static layer => layer.Clip == ExplosionSheet.Fireball) == true;
}

internal static class ParticleEffectDefinitions
{
    internal static bool HasRibbon(VfxEffectKind kind) => kind is VfxEffectKind.ProjectileSmokeTrail or VfxEffectKind.MissileTrail;
    /// <summary>Largest enlargement of an effect, for example the explosion of a large building.</summary>
    internal const float MaximumScale = 1.6f;

    internal static readonly ParticleEffectDefinition[] All = Create();

    /// <summary>Size of this instance against the catalog size. Effects never shrink below it.</summary>
    internal static float Scale(in RenderInstance instance) =>
        Math.Clamp(instance.Transform.Scale.X / All[(int)instance.VfxFeature.Kind].BaseScale, 1, MaximumScale);

    private static ParticleEffectDefinition[] Create()
    {
        var definitions = new ParticleEffectDefinition[Enum.GetValues<VfxEffectKind>().Max(static kind => (int)kind) + 1];
        foreach (var source in VfxPresentationCatalog.All)
        {
            bool supported = ParticleEmitterDescriptor.TryResolve(source.Kind, out var descriptor);
            if (supported) descriptor.Validate();
            Vector4 tint = source.FallbackTint;
            tint.W = descriptor.Visual switch
            {
                ParticleVisualKind.Smoke => .24f,
                ParticleVisualKind.Dust => .18f,
                ParticleVisualKind.Spark => .65f,
                ParticleVisualKind.Fire => .48f,
                _ => .6f
            };
            ParticleLayer[] layers = supported ? ParticleEffectLayers.Create(descriptor, tint) : [];
            float reach = 16, end = 0;
            foreach (var layer in layers)
            {
                layer.Descriptor.Validate();
                reach = MathF.Max(reach, layer.ReachMeters + 16);
                end = MathF.Max(end, layer.EndSeconds);
            }
            definitions[(int)source.Kind] = new(descriptor, layers, end, reach, MathF.Max(16, source.BaseScale.Length() * 2), source.BaseScale.X, source.MaximumDistanceMeters,
                Priority(source.Kind), supported);
        }
        return definitions;
    }

    /// <summary>Ticks for which a burst stays published, so that its last layer can finish.</summary>
    internal static uint PublishedTicks(VfxPresentationDefinition source)
    {
        // Presentation snapshots are published at the fixed 20 Hz simulation rate.
        uint particles = (uint)MathF.Ceiling(All[(int)source.Kind].EndSeconds * 20) + 1;
        return All[(int)source.Kind].Supported ? Math.Max(source.LifetimeTicks, particles) : source.LifetimeTicks;
    }

    private static int Priority(VfxEffectKind kind) => kind switch
    {
        VfxEffectKind.MuzzleInfantry or VfxEffectKind.MuzzleMachineGun or VfxEffectKind.MuzzleTankCannon or
        VfxEffectKind.MuzzleArtillery or VfxEffectKind.ProjectileBulletTracer or VfxEffectKind.ProjectileCannonShell or
        VfxEffectKind.ProjectileMachineGunTracer or VfxEffectKind.ImpactSand or VfxEffectKind.ImpactSnow or
        VfxEffectKind.ImpactBrick or VfxEffectKind.ImpactWood or VfxEffectKind.ImpactWater or
        VfxEffectKind.ArmorRicochet or VfxEffectKind.ArmorPenetration or
        VfxEffectKind.ProjectileArtilleryShell or VfxEffectKind.ProjectileGenericExplosive or
        VfxEffectKind.ImpactDirt or VfxEffectKind.ImpactMetal or VfxEffectKind.ImpactConcrete or VfxEffectKind.ImpactArmor or
        VfxEffectKind.ImpactExplosive or VfxEffectKind.ExplosionSmall or VfxEffectKind.ExplosionMedium or VfxEffectKind.ExplosionAirburst or VfxEffectKind.Flares or
        VfxEffectKind.ExplosionVehicle or VfxEffectKind.ExplosionBuilding or VfxEffectKind.ExplosionAmmunitionSecondary or
        VfxEffectKind.DestructionVehicleBurst or VfxEffectKind.DestructionBuildingBurst => 0,
        VfxEffectKind.SmokeScreen or
        VfxEffectKind.PersistentLightSmoke or VfxEffectKind.PersistentHeavySmoke or VfxEffectKind.PersistentFire or
        VfxEffectKind.DestructionPersistentFire or VfxEffectKind.LogisticsLoading or VfxEffectKind.LogisticsUnloading or
        VfxEffectKind.LogisticsResourceTransfer or VfxEffectKind.LogisticsSupplyTransfer or
        VfxEffectKind.LogisticsRefuel or VfxEffectKind.LogisticsRearm => 1,
        _ => 2
    };
}
