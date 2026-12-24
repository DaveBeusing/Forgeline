using System.Numerics;

namespace ForgeLine.Presentation.EffectSubmission;

/// <summary>
/// One part of an effect with its own start, duration and motion. An effect is a small list of these,
/// evaluated from a single emitter clock.
/// </summary>
internal readonly record struct ParticleLayer(ParticleEmitterDescriptor Descriptor, Vector4 Tint)
{
    /// <summary>Seconds after the event at which the first particle appears. Bursts only.</summary>
    internal float DelaySeconds { get; init; }

    /// <summary>Seconds between two particles, which draws a puff of smoke out into a column. Bursts only.</summary>
    internal float StaggerSeconds { get; init; }

    /// <summary>Upward part of the launch direction against one sideways; negative uses the descriptor's own direction.</summary>
    internal float Rise { get; init; } = -1;

    /// <summary>Share of the wind that carries the particle away, so that a column leans instead of stacking up.</summary>
    internal float WindShare { get; init; }

    /// <summary>0 for what makes the event readable, 1 for its smoke, 2 for detail that yields first when the budget is short.</summary>
    internal int Tier { get; init; }

    /// <summary>Largest particle radius as a share of the picture height; 0 keeps the fixed small-effect limit.</summary>
    internal float MaximumHeightShare { get; init; }

    /// <summary>Brightness of the ground color that replaces the tint: fresh earth is darker, dry dust lighter. 0 keeps the tint.</summary>
    internal float GroundGain { get; init; }

    /// <summary>Particles stand spread over the size of the instance, which is a radius in meters, instead of leaving its middle.</summary>
    internal bool FillsRadius { get; init; }

    /// <summary>Height of the cloud that casts this ground shadow, in meters.</summary>
    internal float CloudHeightMeters { get; init; }

    // A steady light breeze in meters per second. It is only visual and does not come from the simulation.
    private static readonly Vector3 Wind = new(3.2f, 0, 1.4f);

    /// <summary>First drawn radius of a puff against the radius of the cloud. It doubles until the puff fades.</summary>
    internal const float PuffShare = .32f;

    /// <summary>
    /// Place of a puff in a cloud. The puffs spread evenly, and each starts within the radius on the ground.
    /// What grows beyond it is only the fading rim.
    /// </summary>
    internal static Vector3 PuffOffset(int puff, int count, float radius)
    {
        const float goldenAngle = 2.3999632f;
        float distance = radius * (1 - PuffShare) * MathF.Sqrt((puff + .5f) / count);
        (float sin, float cos) = MathF.SinCos(puff * goldenAngle);
        return new(cos * distance, radius * PuffShare * .9f, sin * distance);
    }

    internal float EndSeconds => DelaySeconds + StaggerSeconds * (Descriptor.Count - 1) + Descriptor.LifetimeSeconds;

    internal float ReachMeters => Reach(Descriptor.LifetimeSeconds);

    /// <summary>Distance that no particle exceeds within the given time.</summary>
    internal float Reach(float seconds) => (Descriptor.SpeedMetersPerSecond + WindShare * Wind.Length()) * seconds +
        .5f * MathF.Abs(Descriptor.Gravity) * seconds * seconds;

    internal Vector3 InitialVelocity(float angle, float spread, Quaternion rotation) => Rise < 0
        ? Descriptor.InitialVelocity(angle, spread, rotation)
        : Wind * WindShare + Vector3.Normalize(new Vector3(MathF.Cos(angle), Rise * (.6f + spread * .6f), MathF.Sin(angle))) *
            Descriptor.SpeedMetersPerSecond * (.12f + .88f * Math.Clamp((spread - .3f) / .7f, 0, 1));

    /// <summary>Age of one particle. Continuous sources spread their particles evenly over the lifetime.</summary>
    internal float Age(int particle, int count, float elapsed, bool continuous) => continuous
        ? (elapsed + particle * Descriptor.LifetimeSeconds / count) % Descriptor.LifetimeSeconds
        : elapsed - DelaySeconds - particle * StaggerSeconds;

    /// <summary>Drawn radius against the initial one, matching the vertex shader.</summary>
    internal static float Growth(ParticleVisualKind visual, float fraction) => visual switch
    {
        ParticleVisualKind.Smoke or ParticleVisualKind.Dust => 1 + fraction,
        ParticleVisualKind.Explosion => .5f + 1.5f * fraction,
        ParticleVisualKind.Debris or ParticleVisualKind.GroundShadow => 1,
        _ => 1 - fraction * .3f
    };
}

internal static class ParticleEffectLayers
{
    private static readonly Vector4 FlashTint = new(5, 2.9f, 1.05f, .95f);
    private static readonly Vector4 FireTint = new(1, .27f, .045f, .9f);
    private static readonly Vector4 DebrisTint = new(.05f, .045f, .04f, 1);
    private static readonly Vector4 EarthTint = new(.34f, .27f, .18f, .8f);

    internal static ParticleLayer[] Create(ParticleEmitterDescriptor descriptor, Vector4 tint)
    {
        VfxEffectKind kind = descriptor.Effect;
        switch (kind)
        {
            // Tank gun: a short crack with a small kick of earth.
            case VfxEffectKind.ExplosionSmall:
            case VfxEffectKind.ImpactExplosive:
                return
                [
                    Flash(3.4f, .14f),
                    Fire(6, .5f, 1.2f, 5),
                    Earth(8, 1.2f, .9f, 10, .75f),
                    GroundDust(7, 1.8f, 1.3f, 3.5f, .4f),
                    Smoke(5, .1f, .12f, 2.6f, 1.2f, 2.4f, new(.17f, .14f, .105f, .55f)),
                    Debris(5, 1.1f, .16f, 11)
                ];
            // Artillery: little fire, a tall fountain of earth and a wide dust ring.
            case VfxEffectKind.ExplosionMedium:
                return
                [
                    Flash(6.5f, .18f),
                    Fire(7, .6f, 2, 6),
                    Earth(18, 2.3f, 2, 22, .9f),
                    GroundDust(14, 3.4f, 2.8f, 7, .5f),
                    Smoke(8, .35f, .16f, 5, 2.7f, 3.4f, new(.16f, .13f, .095f, .65f)),
                    Debris(12, 2, .28f, 19),
                    Shadow(9, 5.5f, .32f, 6)
                ];
            // Vehicle loss: fire dominates and leaves a dark column.
            case VfxEffectKind.ExplosionVehicle:
            case VfxEffectKind.ExplosionAmmunitionSecondary:
                return
                [
                    Flash(8.5f, .2f),
                    Fire(14, 1.3f, 3, 8),
                    Smoke(13, .35f, .24f, 7, 3.1f, 5, new(.055f, .052f, .05f, .8f)),
                    GroundDust(10, 2.8f, 2.4f, 6, .4f),
                    Debris(14, 1.9f, .3f, 16),
                    Shadow(11, 9.5f, .4f, 10)
                ];
            // Building loss: several fireballs, collapsing dust and the tallest column.
            case VfxEffectKind.ExplosionBuilding:
                return
                [
                    Flash(16, .28f),
                    Fire(20, 1.9f, 6, 13),
                    Smoke(18, .5f, .3f, 9, 6.4f, 6.5f, new(.1f, .094f, .088f, .8f)),
                    GroundDust(22, 5.5f, 5.5f, 9, .55f),
                    Earth(10, 2.2f, 2.8f, 17, .7f) with { Tier = 2 },
                    Debris(18, 2.4f, .6f, 21),
                    Shadow(16, 14, .45f, 16)
                ];
            // Smoke screen: puffs that stand inside the simulated radius.
            case VfxEffectKind.SmokeScreen:
                return [new(Part(ParticleVisualKind.Smoke, 22, 5, 4, .2f, 0), new(.62f, .63f, .62f, .85f)) { FillsRadius = true, MaximumHeightShare = .5f }];
            // Smoke that stays above wrecks and burning buildings.
            case VfxEffectKind.PersistentHeavySmoke:
                return Column(12, 6, 1.5f, 3.2f, new(.055f, .052f, .05f, .7f), 6, 8, .26f);
            case VfxEffectKind.DestructionSmokePlume:
                return Column(14, 8, 3.2f, 4.2f, new(.085f, .08f, .076f, .7f), 11, 13, .32f);
            default:
                bool ground = kind is VfxEffectKind.ImpactDirt or VfxEffectKind.PersistentDust or
                    VfxEffectKind.DestructionDustCloud or VfxEffectKind.DestructionDebris;
                return [new(descriptor, tint) { GroundGain = kind == VfxEffectKind.ImpactDirt ? .5f : ground ? 1.15f : 0 }];
        }

        ParticleLayer Flash(float radius, float life) => new(Part(ParticleVisualKind.Flash, 1, life, radius, 0, 0), FlashTint)
        { MaximumHeightShare = .1f };

        ParticleLayer Fire(int count, float life, float radius, float speed) =>
            new(Part(ParticleVisualKind.Explosion, count, life, radius, speed, .3f), FireTint) { Rise = .9f, MaximumHeightShare = .07f };

        ParticleLayer Earth(int count, float life, float radius, float speed, float opacity) =>
            new(Part(ParticleVisualKind.Dust, count, life, radius, speed, -9.8f), EarthTint with { W = opacity })
            { Rise = 2.4f, GroundGain = .36f, MaximumHeightShare = .05f };

        ParticleLayer GroundDust(int count, float life, float radius, float speed, float opacity) =>
            new(Part(ParticleVisualKind.Dust, count, life, radius, speed, .05f), EarthTint with { W = opacity })
            { DelaySeconds = .06f, Rise = .12f, WindShare = .4f, Tier = 2, GroundGain = 1.2f, MaximumHeightShare = .06f };

        ParticleLayer Smoke(int count, float delay, float stagger, float life, float radius, float speed, Vector4 color) =>
            new(Part(ParticleVisualKind.Smoke, count, life, radius, speed, -.12f), color)
            { DelaySeconds = delay, StaggerSeconds = stagger, Rise = 5, WindShare = 1, Tier = 1, MaximumHeightShare = .07f };

        ParticleLayer Debris(int count, float life, float radius, float speed) =>
            new(Part(ParticleVisualKind.Debris, count, life, radius, speed, -9.8f), DebrisTint) { Rise = 2, Tier = 2 };

        ParticleLayer Shadow(float radius, float life, float opacity, float height) =>
            new(Part(ParticleVisualKind.GroundShadow, 1, life, radius, 0, 0), new(0, 0, 0, opacity))
            { DelaySeconds = .2f, Tier = 1, MaximumHeightShare = .2f, CloudHeightMeters = height };

        ParticleLayer[] Column(int count, float life, float radius, float speed, Vector4 color, float shadow, float height, float opacity) =>
        [
            new(Part(ParticleVisualKind.Smoke, count, life, radius, speed, -.1f), color) { Rise = 6, WindShare = 1, MaximumHeightShare = .06f },
            // Two overlapping shadows keep the darkness steady while each one fades in and out.
            new(Part(ParticleVisualKind.GroundShadow, 2, life, shadow, 0, 0), new(0, 0, 0, opacity))
            { Tier = 1, MaximumHeightShare = .2f, CloudHeightMeters = height }
        ];

        ParticleEmitterDescriptor Part(ParticleVisualKind visual, int count, float life, float radius, float speed, float gravity) =>
            descriptor with
            {
                Visual = visual, Count = count, LifetimeSeconds = life, RadiusMeters = radius,
                SpeedMetersPerSecond = speed, Gravity = gravity, Priority = visual == ParticleVisualKind.Debris ? 2 : descriptor.Priority
            };
    }
}
