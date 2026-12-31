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

    /// <summary>Clouds of the picture sheet that this layer plays instead of drawing them by formula.</summary>
    internal SheetClip? Clip { get; init; }

    /// <summary>Left out on Low, which keeps the same explosion with fewer parts.</summary>
    internal bool Extra { get; init; }

    /// <summary>Number of particles that follow each other on the same path, as dust behind a thrown clod. 0 lets each fly on its own.</summary>
    internal int Trail { get; init; }

    /// <summary>Seconds between two particles of a trail.</summary>
    internal float TrailSeconds { get; init; }

    /// <summary>Share of the speed against the air that is lost per second.</summary>
    internal float Drag { get; init; }

    /// <summary>Share of the speed of the source that the particles take along.</summary>
    internal float Inherited { get; init; }

    internal Vector3 Drift => Wind * WindShare;

    /// <summary>Clouds without sharp edges. Few large ones can stand for many of them.</summary>
    internal bool IsSoft => Clip is { } clip ? !clip.Lies : FillsRadius || Descriptor.Visual is
        ParticleVisualKind.Smoke or ParticleVisualKind.Dust or ParticleVisualKind.Explosion or ParticleVisualKind.Fire;

    internal ParticleLaunch Launch => Rise >= 0 ? ParticleLaunch.Rise : Descriptor.Effect == VfxEffectKind.EjectedCasing ? ParticleLaunch.Casing
        : Descriptor.Visual switch
        {
            ParticleVisualKind.Dust => ParticleLaunch.Dust,
            ParticleVisualKind.Smoke or ParticleVisualKind.Fire => ParticleLaunch.Plume,
            ParticleVisualKind.Muzzle => ParticleLaunch.Muzzle,
            _ => ParticleLaunch.Burst
        };

    /// <summary>What is thrown up and solid enough to lie on the ground afterwards, and the dust that such a part draws behind it.</summary>
    internal bool Lands => Clip is null && Descriptor.Gravity < 0 && Descriptor.Visual is
        ParticleVisualKind.Debris or ParticleVisualKind.Casing or ParticleVisualKind.Spark or ParticleVisualKind.Ribbon;

    // A steady light breeze in meters per second. It is only visual and does not come from the simulation.
    // Smoke keeps close to its fire, so it drifts slower than the clouds.
    private static readonly Vector3 Wind = WindField.Direction * 3.5f;

    /// <summary>First drawn radius of a puff against the radius of the cloud. It doubles until the puff fades.</summary>
    internal const float PuffShare = .38f;

    /// <summary>
    /// Place of a puff in a cloud. The puffs spread evenly, and each starts within the radius on the ground.
    /// What grows beyond it is only the fading rim.
    /// </summary>
    internal static Vector3 PuffOffset(int puff, int count, float radius)
    {
        int outer = Math.Max(1, count * 2 / 3);
        bool border = puff < outer;
        int ringCount = border ? outer : count - outer;
        float angle = MathF.Tau * (border ? puff : puff - outer + .5f) / ringCount;
        float distance = radius * (border ? 1 - PuffShare : .25f);
        (float sin, float cos) = MathF.SinCos(angle);
        return new(cos * distance, radius * PuffShare * .9f, sin * distance);
    }

    internal float EndSeconds => DelaySeconds + StaggerSeconds * (Descriptor.Count - 1) + TrailSeconds * Math.Max(0, Trail - 1) +
        Descriptor.LifetimeSeconds;

    internal float ReachMeters => Reach(Descriptor.LifetimeSeconds);

    /// <summary>Distance that no particle exceeds within the given time.</summary>
    internal float Reach(float seconds) => (Descriptor.SpeedMetersPerSecond + WindShare * Wind.Length()) * seconds +
        .5f * MathF.Abs(Descriptor.Gravity) * seconds * seconds;

    /// <summary>A picture grows by itself, and its cloud covers less than half of it. The rest costs next to nothing.</summary>
    internal const float PictureShare = .65f;

    /// <summary>
    /// Sum of the squared sizes of the particles from first to end, against a particle of the initial size. Their ages lie
    /// at equal distances, so the sum needs no loop, except for staggered trails.
    /// </summary>
    internal float CoveredArea(int first, int end, int count, float elapsed, bool continuous)
    {
        int active = end - first;
        if (FillsRadius) return active;
        if (Clip is not null) return active * PictureShare * PictureShare;
        (float initial, float growth) = Growth(Descriptor.Visual);
        if (growth == 0) return active * initial * initial;
        float life = Descriptor.LifetimeSeconds;
        // The oldest particles come first, except for continuous sources.
        if (continuous) return Sum(count, elapsed % (life / count) / life, 1f / count);
        float age = elapsed - DelaySeconds;
        if (Trail == 0) return Sum(active, (age - first * StaggerSeconds) / life, -StaggerSeconds / life);
        float area = 0;
        if (StaggerSeconds > 0)
        {
            // Every particle of a staggered trail has an age of its own. Such layers have few particles.
            for (int i = first; i < end; i++)
                area += Sum(1, Math.Clamp((age - i * StaggerSeconds - i % Trail * TrailSeconds) / life, 0, 1), 0);
            return area;
        }
        for (int i = 0; i < Trail; i++) area += Sum(1, Math.Clamp((age - i * TrailSeconds) / life, 0, 1), 0);
        return area * active / Trail;

        float Sum(int number, float share, float step)
        {
            float start = initial + growth * share, change = growth * step;
            float sum = number * (number - 1) * .5f, squares = sum * (2 * number - 1) / 3;
            return number * start * start + 2 * start * change * sum + change * change * squares;
        }
    }

    /// <summary>Drawn radius at the start and what it gains until the end, matching the vertex shader.</summary>
    private static (float Initial, float Growth) Growth(ParticleVisualKind visual) => visual switch
    {
        ParticleVisualKind.Smoke or ParticleVisualKind.Dust => (1, 1),
        ParticleVisualKind.Explosion => (.5f, 1.5f),
        ParticleVisualKind.Debris or ParticleVisualKind.Casing or ParticleVisualKind.GroundShadow or ParticleVisualKind.SmokeBase => (1, 0),
        _ => (1, -.3f)
    };
}

internal static class ParticleEffectLayers
{
    // Glowing splinters are light and slow down soon. Clods keep most of their speed.
    private const float SparkDrag = 1.2f, ClodDrag = .2f;
    private static readonly Vector4 FlashTint = new(5, 2.9f, 1.05f, .95f);
    private static readonly Vector4 DebrisTint = new(.05f, .045f, .04f, 1);
    private static readonly Vector4 EarthTint = new(.34f, .27f, .18f, .8f);

    internal static ParticleLayer[] Create(ParticleEmitterDescriptor descriptor, Vector4 tint)
    {
        VfxEffectKind kind = descriptor.Effect;
        switch (kind)
        {
            case VfxEffectKind.MuzzleInfantry:
                return Muzzle(4, .11f, .52f, 10, new(3.2f, 2.4f, .9f, .95f), .45f);
            case VfxEffectKind.MuzzleMachineGun:
                return Muzzle(6, .13f, .65f, 13, new(4, 1.65f, .25f, .95f), .65f);
            case VfxEffectKind.MuzzleTankCannon:
                return Muzzle(8, .14f, 1, 16, new(5, 2.1f, .4f, 1), 1.1f);
            case VfxEffectKind.MuzzleArtillery:
                return Muzzle(10, .15f, 1.35f, 18, new(5.5f, 3.8f, 1.7f, 1), 1.5f);
            case VfxEffectKind.ImpactSand:
                return SurfaceDust(new(.72f, .57f, .3f, .65f), 1.6f, 1.5f, 1.8f, 4, .045f);
            case VfxEffectKind.ImpactSnow:
                return SurfaceDust(new(.84f, .9f, .98f, .8f), 2, 1.2f, 1, 6, .07f);
            case VfxEffectKind.ImpactConcrete:
                return SurfaceDust(new(.52f, .5f, .46f, .7f), 1.1f, .8f, 2, 6, .12f);
            case VfxEffectKind.ImpactBrick:
                return SurfaceDust(new(.48f, .19f, .1f, .75f), 1.25f, 1, 2.5f, 8, .14f);
            case VfxEffectKind.ImpactWood:
                return SurfaceDust(new(.32f, .19f, .085f, .7f), .9f, .6f, 1.2f, 7, .09f);
            case VfxEffectKind.ImpactWater:
                return [new(Part(ParticleVisualKind.Dust, 8, .8f, .24f, 5, -9.8f), new(.65f, .8f, .95f, .85f)) { Rise = 3 },
                    Pictures(ExplosionSheet.Ring, Part(ParticleVisualKind.Dust, 1, .9f, 2.5f, 0, 0), new(.72f, .85f, 1, .45f))];
            case VfxEffectKind.ArmorRicochet:
                return [new(Part(ParticleVisualKind.Spark, 12, .7f, .11f, 14, -9.8f), new(2.2f, 1.4f, .3f, 1)) { Drag = SparkDrag }];
            case VfxEffectKind.ArmorPenetration:
                return [new(Part(ParticleVisualKind.Flash, 1, .16f, 1.45f, 0, 0), new(5, 1.1f, .2f, 1)),
                    new(Part(ParticleVisualKind.Spark, 4, .35f, .1f, 4, -9.8f), new(2, .55f, .12f, .9f)) { Drag = SparkDrag },
                    Smoke(2, .06f, .1f, 1.3f, .55f, 1, new(.08f, .065f, .05f, .6f))];
            // Tank gun: a short crack with a small kick of earth.
            case VfxEffectKind.ExplosionSmall:
            case VfxEffectKind.ImpactExplosive:
                return
                [
                    Flash(3.4f, .12f),
                    Fire(1, .5f, 3.6f, 0),
                    Earth(1, 1.3f, 5.2f, .95f),
                    DustRing(5.6f, 1.2f, .55f),
                    Smoke(3, .15f, .2f, 2.6f, 3, 2.2f, new(.17f, .14f, .105f, .5f)),
                    Clods(6, 1.2f, .14f, 11),
                    Sparks(1, .5f, 4.5f)
                ];
            // A shell that bursts in the sky: a short flash and a dark puff that hangs in the wind.
            case VfxEffectKind.ExplosionAirburst:
                return
                [
                    Flash(2.4f, .1f),
                    Fire(1, .3f, 1.8f, 0) with { Rise = 0 },
                    Smoke(2, .08f, .1f, 2.4f, 2.1f, .5f, new(.07f, .068f, .066f, .75f)) with { Rise = 0 },
                    Sparks(1, .35f, 3.2f)
                ];
            // Burning lures fall to both sides of the aircraft and draw white smoke behind them.
            case VfxEffectKind.Flares:
                return
                [
                    new(Part(ParticleVisualKind.Flash, 8, 2.6f, .75f, 15, -5), new(7, 5.2f, 3, 1)) { Rise = .15f, StaggerSeconds = .1f, Drag = .5f, MaximumHeightShare = .03f },
                    new(Part(ParticleVisualKind.Ribbon, 32, 2.8f, .4f, 15, -5), new(.85f, .85f, .84f, .5f))
                        { Rise = .15f, StaggerSeconds = .1f, Trail = 4, TrailSeconds = .09f, DelaySeconds = .05f, Drag = .5f, Tier = 1 }
                ];
            // Artillery: little fire, a tall fountain of earth and a wide dust ring.
            case VfxEffectKind.ExplosionMedium:
                return
                [
                    Flash(6.5f, .16f),
                    Earth(2, 2.6f, 10, 1),
                    Fire(1, .45f, 5.5f, 0),
                    DustRing(10.5f, 2.6f, .7f),
                    Smoke(4, .5f, .3f, 5, 6, 2.6f, new(.16f, .13f, .095f, .5f)),
                    Shadow(9, 5.5f, .3f, 6),
                    ShockRing(10.5f, .35f),
                    Clods(8, 2, .26f, 18),
                    ClodTrails(8, 2, .5f, 18)
                ];
            // Vehicle loss: fire dominates and leaves a dark column.
            case VfxEffectKind.ExplosionVehicle:
                return
                [
                    Flash(8.5f, .18f),
                    Fire(3, 1.7f, 9.5f, 2.2f) with { StaggerSeconds = .13f },
                    FuelSmoke(8, .55f, .42f, 6, 7.5f, 4.2f, new(.05f, .047f, .045f, .85f)),
                    DustRing(12, 2.2f, .45f),
                    Shadow(11, 9, .4f, 10),
                    ShockRing(12.8f, .4f),
                    Fragments(1, 1.5f, 12.8f),
                    Sparks(1, 1, 11)
                ];
            // Ammunition cooks off: a white flash, small fireballs that jump away and showers of sparks one after another.
            case VfxEffectKind.ExplosionAmmunitionSecondary:
                return
                [
                    Flash(11, .22f) with { Tint = new(6, 5, 3.6f, 1) },
                    Fire(5, .95f, 5.5f, 11) with { StaggerSeconds = .16f },
                    Sparks(4, 1.1f, 13) with { Tier = 0, StaggerSeconds = .24f, Extra = false },
                    FuelSmoke(7, .4f, .35f, 5, 6, 4.5f, new(.13f, .12f, .11f, .7f)),
                    Shadow(10, 7, .35f, 9),
                    ShockRing(16, .45f),
                    Fragments(2, 1.4f, 14)
                ];
            // Building loss: several fireballs, collapsing dust and the tallest column.
            case VfxEffectKind.ExplosionBuilding:
                return
                [
                    Flash(16, .26f),
                    Fire(5, 2.3f, 13.5f, 7) with { StaggerSeconds = .2f },
                    FuelSmoke(12, .9f, .55f, 9, 13, 5.5f, new(.085f, .08f, .075f, .85f)),
                    DustRing(16, 5, .8f) with { Tier = 0 },
                    Earth(2, 3.2f, 15, .85f) with { GroundGain = .5f, Tier = 2 },
                    Shadow(16, 14, .45f, 16),
                    ShockRing(16, .5f),
                    Fragments(2, 2, 16),
                    Sparks(2, 1.4f, 15) with { StaggerSeconds = .3f }
                ];
            // Smoke screen: puffs that stand inside the simulated radius.
            case VfxEffectKind.SmokeScreen:
                return [
                    new(Part(ParticleVisualKind.SmokeBase, 1, 5, 4, 0, 0), new(.62f, .63f, .62f, .8f)),
                    new(Part(ParticleVisualKind.Smoke, 22, 5, 4, .1f, 0), new(.62f, .63f, .62f, .85f)) { FillsRadius = true, MaximumHeightShare = .5f, Tier = 1 }
                ];
            // Smoke that stays above wrecks and burning buildings.
            case VfxEffectKind.PersistentHeavySmoke:
                return Column(12, 6, 1.5f, 3.2f, new(.055f, .052f, .05f, .7f), 6, 8, .26f);
            case VfxEffectKind.PersistentLightSmoke:
                return Column(8, 5, 1.2f, 1.8f, new(.24f, .23f, .22f, .55f), 3, 5, .15f);
            case VfxEffectKind.DestructionSmokePlume:
                return Column(14, 8, 3.2f, 4.2f, new(.085f, .08f, .076f, .7f), 11, 13, .32f);
            default:
                bool ground = kind is VfxEffectKind.ImpactDirt or VfxEffectKind.PersistentDust or
                    VfxEffectKind.DestructionDustCloud or VfxEffectKind.DestructionDebris;
                return [new(descriptor, tint) { GroundGain = kind == VfxEffectKind.ImpactDirt ? .5f : ground ? 1.15f : 0,
                    WindShare = descriptor.Visual is ParticleVisualKind.Smoke or ParticleVisualKind.Dust ? .25f : 0,
                    Inherited = kind == VfxEffectKind.EjectedCasing ? 1 : 0, Drag = descriptor.Visual == ParticleVisualKind.Spark ? SparkDrag : 0 }];
        }

        ParticleLayer[] Muzzle(int count, float life, float radius, float speed, Vector4 color, float smoke) =>
        [
            new(Part(ParticleVisualKind.Muzzle, count, life, radius, speed, 0), color) { Inherited = 1 },
            new(Part(ParticleVisualKind.Smoke, 2, .1f, smoke, 1, 0), new(.32f, .3f, .27f, .35f))
                { DelaySeconds = .02f, Tier = 1, WindShare = .35f, Rise = 2, Inherited = .5f }
        ];

        ParticleLayer[] SurfaceDust(Vector4 color, float life, float radius, float speed, int chips, float chipRadius) =>
        [
            new(Part(ParticleVisualKind.Dust, 3, life, radius, speed, -.1f), color),
            new(Part(ParticleVisualKind.Debris, chips, .8f, chipRadius, speed * 2, -9.8f), color with { W = 1 }) { Tier = 2 }
        ];

        ParticleLayer Flash(float radius, float life) => new(Part(ParticleVisualKind.Flash, 1, life, radius, 0, 0), FlashTint)
        { MaximumHeightShare = .1f };

        ParticleLayer Fire(int count, float life, float radius, float speed) => Pictures(ExplosionSheet.Fireball,
            Part(ParticleVisualKind.Explosion, count, life, radius, speed, .3f), new(.075f, .068f, .062f, 1)) with { Rise = .5f };

        // A second fountain follows as the soil that was thrown higher.
        ParticleLayer Earth(int count, float life, float radius, float opacity) => Pictures(ExplosionSheet.Earth,
            Part(ParticleVisualKind.Dust, count, life, radius, .4f, 0), EarthTint with { W = opacity }) with
            { Rise = 1, GroundGain = .42f, StaggerSeconds = .1f };

        ParticleLayer DustRing(float radius, float life, float opacity) => Pictures(ExplosionSheet.Ring,
            Part(ParticleVisualKind.Dust, 1, life, radius, 0, 0), EarthTint with { W = opacity }) with
            { DelaySeconds = .05f, Tier = 2, GroundGain = 1.1f, MaximumHeightShare = .3f };

        // The pressure wave itself: a pale ring that has crossed the ground before the dust rises.
        ParticleLayer ShockRing(float radius, float life) => Pictures(ExplosionSheet.Ring,
            Part(ParticleVisualKind.Dust, 1, life, radius, 0, 0), new(1.1f, 1.05f, .95f, .3f)) with
            { Tier = 2, Extra = true, MaximumHeightShare = .3f };

        ParticleLayer Smoke(int count, float delay, float stagger, float life, float radius, float speed, Vector4 color) =>
            Pictures(ExplosionSheet.Smoke, Part(ParticleVisualKind.Smoke, count, life, radius, speed, -.12f), color) with
            { DelaySeconds = delay, StaggerSeconds = stagger, Rise = 5, WindShare = 1, Tier = 1 };

        // Burning fuel feeds the column from the first moment, so a part of it belongs to what makes the event readable.
        ParticleLayer FuelSmoke(int count, float delay, float stagger, float life, float radius, float speed, Vector4 color) =>
            Smoke(count, delay, stagger, life, radius, speed, color);

        ParticleLayer Sparks(int count, float life, float radius) => Pictures(ExplosionSheet.Sparks,
            Part(ParticleVisualKind.Spark, count, life, radius, 0, 0), new(0, 0, 0, 1)) with { Tier = 2, Extra = true };

        ParticleLayer Fragments(int count, float life, float radius) => Pictures(ExplosionSheet.Debris,
            Part(ParticleVisualKind.Debris, count, life, radius, 0, 0), new(.12f, .11f, .1f, 1)) with { Tier = 2, StaggerSeconds = .1f };

        ParticleLayer Clods(int count, float life, float radius, float speed) =>
            new(Part(ParticleVisualKind.Debris, count, life, radius, speed, -9.8f), DebrisTint) { Rise = 2, Tier = 2, Drag = ClodDrag };

        // Same paths as the clods, a little later.
        ParticleLayer ClodTrails(int count, float life, float radius, float speed) =>
            new(Part(ParticleVisualKind.Ribbon, count * 4, life, radius, speed, -9.8f), EarthTint with { W = .5f })
            { Rise = 2, Tier = 2, GroundGain = .7f, Trail = 4, TrailSeconds = .055f, DelaySeconds = .04f, Drag = ClodDrag };

        static ParticleLayer Pictures(SheetClip clip, ParticleEmitterDescriptor part, Vector4 color) =>
            new(part, color) { Clip = clip, MaximumHeightShare = .22f };

        ParticleLayer Shadow(float radius, float life, float opacity, float height) =>
            new(Part(ParticleVisualKind.GroundShadow, 1, life, radius, 0, 0), new(0, 0, 0, opacity))
            { DelaySeconds = .2f, Tier = 1, MaximumHeightShare = .2f, CloudHeightMeters = height };

        ParticleLayer[] Column(int count, float life, float radius, float speed, Vector4 color, float shadow, float height, float opacity) =>
        [
            new(Part(ParticleVisualKind.Smoke, count, life, radius, speed, -.1f), color) { Clip = ExplosionSheet.Smoke, Rise = 6, WindShare = 1, MaximumHeightShare = .06f, Inherited = .6f },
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
