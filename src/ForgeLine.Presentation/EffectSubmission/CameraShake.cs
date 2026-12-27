using System.Numerics;

namespace ForgeLine.Presentation.EffectSubmission;

/// <summary>
/// The jolt that a large explosion gives the picture. It follows from the visible effects of one snapshot alone, so an
/// event that the player may not see never moves the camera. Input keeps using the camera without it.
/// </summary>
public static class CameraShake
{
    /// <summary>Largest offset against the distance of the camera, about five pixels on a full HD picture.</summary>
    internal const float MaximumShare = .0045f;

    public static Vector3 Offset(RenderWorld world, RtsCamera camera, float alpha)
    {
        if (world.CurrentSnapshot is not { } snapshot) return default;
        double tick = snapshot.Tick.Value + (float.IsFinite(alpha) ? Math.Clamp(alpha, 0, 1) : 0);
        float across = 0, along = 0, power = 0;
        for (int i = 0; i < world.InstanceCount; i++)
        {
            ref readonly RenderInstance instance = ref snapshot.Instances[i];
            if (!instance.VfxFeature.IsSpecified || instance.VfxFeature.Continuous || instance.VfxFeature.SpawnedAtTick == 0 ||
                (instance.Visibility & RenderVisibilityMask.World) == 0) continue;
            (float strength, float life) = instance.VfxFeature.Kind switch
            {
                VfxEffectKind.ExplosionMedium => (.4f, .4f),
                VfxEffectKind.ExplosionVehicle => (.45f, .5f),
                VfxEffectKind.ExplosionAmmunitionSecondary => (.6f, .6f),
                VfxEffectKind.ExplosionBuilding => (1, .9f),
                _ => default
            };
            float age = (float)(Math.Max(0, tick - instance.VfxFeature.SpawnedAtTick) * snapshot.TickDuration.TotalSeconds);
            if (strength <= 0 || age >= life) continue;
            float far = Vector3.Distance(instance.Transform.Position, camera.Target) / (camera.Distance * 1.1f + 40);
            strength *= MathF.Max(0, 1 - far) * (1 - age / life) * (1 - age / life);
            if (!(strength > .01f)) continue;
            float phase = (instance.VfxFeature.EmitterId ^ instance.Entity.Index) % 64 * .7f;
            across += strength * MathF.Sin(age * 71 + phase);
            along += strength * MathF.Sin(age * 57 + phase * 1.9f + 1);
            power += strength;
        }
        // Many explosions at once shake no harder than the strongest one could.
        if (power > 1) { across /= power; along /= power; }
        return (camera.GroundRight * across + Vector3.UnitY * along) * (camera.Distance * MaximumShare);
    }
}
