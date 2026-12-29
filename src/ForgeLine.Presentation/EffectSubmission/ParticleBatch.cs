using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation.EffectSubmission;

/// <summary>How the particles of a batch leave their origin.</summary>
internal enum ParticleLaunch
{
    /// <summary>In all directions, upwards by <see cref="ParticleLayer.Rise"/>.</summary>
    Rise, Dust, Plume, Muzzle, Casing, Burst,
    /// <summary>They lie on the ground. The direction is the one of the ground.</summary>
    Lying,
    /// <summary>A single ribbon along the direction.</summary>
    Segment
}

/// <summary>
/// The particles of one effect layer in one picture. Everything about a particle follows from these values and its number,
/// so nothing has to be kept from one picture to the next. <c>ParticleClouds.cs.hlsl</c> reads the same layout.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ParticleBatch
{
    internal const int SizeInBytes = 160;
    internal const uint Continuous = 1 << 4, Lands = 1 << 5, HasPictures = 1 << 6, FillsRadius = 1 << 7;

    internal Vector3 Origin;
    internal float Elapsed;
    internal Vector4 Tint;
    /// <summary>A rotation, or the direction of <see cref="ParticleLaunch.Lying"/> and <see cref="ParticleLaunch.Segment"/>.</summary>
    internal Vector4 Turn;
    internal uint Seed;
    /// <summary>Number of the first particle that is alive, and how many the layer has.</summary>
    internal int First, Count;
    /// <summary>Place of the first living particle in the picture.</summary>
    internal int Start;
    internal float Radius, Gravity, Life, Speed;
    internal float Rise, Delay, Stagger, TrailSeconds;
    /// <summary>Speed that all particles share: wind, and what they take over from their source.</summary>
    internal Vector3 Drift;
    /// <summary>Share of the speed against the air that is lost per second.</summary>
    internal float Drag;
    /// <summary>Kind of the first variant and the distance to the next one.</summary>
    internal float Kind, KindStep;
    internal uint Look;
    internal float LargestTurn;
    /// <summary>The launch in the lowest four bits, then the flags above.</summary>
    internal uint Options;
    internal int Trail;
    internal float CloudRadius;
    internal int Variants;
    /// <summary>Zero as long as every particle is drawn. Otherwise each drawn one stands for this many, see <see cref="GraphicsParticle.StandFor"/>.</summary>
    internal float Layers;
    /// <summary>How many particles are drawn. The last one may be drawn in part, so that nothing appears or vanishes at once.</summary>
    internal float Kept;
    /// <summary>Spreads the drawn ones evenly over the layer. It has no common divisor with <see cref="Count"/>.</summary>
    internal int Stride;
    /// <summary>Size of the drawn particles against the usual one.</summary>
    internal float Enlarged;

    /// <summary>Draws only a share of the particles, but larger and denser ones, so that the cloud stays as thick as before.</summary>
    internal void Thin(float share)
    {
        // The edge of a cloud that fills a radius shows where nobody sees through, so its puffs keep their size.
        float largest = (Options & FillsRadius) != 0 ? 1 : MathF.Min(1.25f, LargestRadius / Radius);
        share = Math.Max(share, 1f / Count);
        if (share >= 1) return;
        (Layers, Kept, Stride, Enlarged) = (1 / share, share * Count, EvenStride(Count), MathF.Min(largest, MathF.Pow(share, -.1f)));
    }

    private readonly float LargestRadius => (Options & HasPictures) != 0 ? 28 : 16;

    internal static int EvenStride(int count)
    {
        int stride = Math.Max(1, (int)MathF.Round(count * .618f));
        while (Gcd(stride, count) != 1) stride++;
        return stride;

        static int Gcd(int a, int b) { while (b != 0) (a, b) = (b, a % b); return a; }
    }
}

/// <summary>
/// The same steps as <c>ParticleClouds.cs.hlsl</c>. The game uses them where the graphics card must not compute anything,
/// and tests compare both.
/// </summary>
internal static class ParticleMotion
{
    internal const float SmallestSpread = .3f;
    /// <summary>A flight is followed in this many equal steps of the lifetime. They do not depend on the frame rate.</summary>
    internal const int FlightSteps = 24, Refinements = 6;
    /// <summary>What is left of the speed after hitting the ground, away from it and along it.</summary>
    internal const float Bounce = .3f, Slide = .5f;
    /// <summary>Seconds of its path that a ribbon covers, and turns of a cartridge case. The vertex shader has the same numbers.</summary>
    internal const float RibbonSeconds = .12f, CasingTurns = 18;

    internal static uint Seed(uint seed, int path)
    {
        uint value = seed ^ unchecked((uint)path * 277803737U);
        value ^= value >> 16;
        value = unchecked(value * 2246822519U);
        return value ^ (value >> 13);
    }

    /// <summary>Writes the living particles and returns their number.</summary>
    internal static int Expand(ReadOnlySpan<ParticleBatch> batches, int total, ParticleHeights? ground, Span<GraphicsParticle> target)
    {
        int written = 0;
        for (int i = 0; i < batches.Length; i++)
        {
            ref readonly ParticleBatch batch = ref batches[i];
            int count = (i + 1 < batches.Length ? batches[i + 1].Start : total) - batch.Start;
            for (int particle = 0; particle < count; particle++)
                if (TryCreate(batch, batch.First + particle, ground, out GraphicsParticle created)) target[written++] = created;
        }
        return written;
    }

    internal static bool TryCreate(in ParticleBatch batch, int particle, ParticleHeights? ground, out GraphicsParticle created)
    {
        created = default;
        var launch = (ParticleLaunch)(batch.Options & 15);
        Vector3 direction = new(batch.Turn.X, batch.Turn.Y, batch.Turn.Z);
        if (launch == ParticleLaunch.Segment)
        {
            created = new(new(batch.Origin, batch.Elapsed), new(direction, batch.Life), batch.Tint, new(batch.Radius, 0, batch.Kind, 0));
            return true;
        }
        float layers = 1, radius = batch.Radius, alpha = batch.Tint.W;
        if (batch.Layers > 0)
        {
            layers = Math.Clamp(batch.Kept - particle * batch.Stride % batch.Count, 0, 1) * batch.Layers;
            if (layers <= 0) return false;
            radius *= batch.Enlarged;
            alpha = GraphicsParticle.StandFor(alpha, layers);
        }
        float age = Age(batch, particle);
        // Dust behind a clod starts and ends later than the clod.
        if (batch.Trail > 0 && (age < 0 || age >= batch.Life)) return false;
        uint seed = Seed(batch.Seed, batch.Trail > 0 ? particle / batch.Trail : particle);
        float angle = (seed & 65535) / 65535f * MathF.Tau;
        float spread = SmallestSpread + ((seed >> 16) & 255) / 255f * .7f;
        Vector3 speed = launch == ParticleLaunch.Lying ? direction : Launch(batch, launch, angle, spread);
        Vector3 place = batch.Origin;
        if ((batch.Options & ParticleBatch.FillsRadius) != 0) place += ParticleLayer.PuffOffset(particle, batch.Count, batch.CloudRadius);
        float kind = batch.Kind, gravity = batch.Gravity;
        if ((batch.Options & ParticleBatch.HasPictures) != 0)
        {
            // Events count upwards, so neighbors start with different variants. The clouds of one event take turns.
            kind += unchecked(batch.Look + (uint)particle) % (uint)batch.Variants * batch.KindStep;
            angle = (angle / MathF.Tau * 2 - 1) * batch.LargestTurn + ((seed >> 24 & 1) == 0 ? 0 : ParticlePicture.Mirrored);
        }
        bool lands = ground is not null && (batch.Options & ParticleBatch.Lands) != 0;
        if (launch != ParticleLaunch.Lying && (lands || batch.Drag > 0))
        {
            float landed = lands ? Landing(batch, place, speed, ground!) : float.PositiveInfinity;
            if (batch.Kind == (float)ParticleVisualKind.Ribbon)
            {
                float before = MathF.Max(0, age - RibbonSeconds);
                if (before >= landed) return false;
                Vector3 start = place + Flight(batch, speed, before);
                speed = place + Flight(batch, speed, MathF.Min(age, landed)) - start;
                place = start;
            }
            else
            {
                float moved = age;
                place = age <= landed ? place + Flight(batch, speed, age) : Rebound(batch, place, speed, landed, age, ground!, out moved);
                // A cartridge case lies still from here on.
                if (batch.Kind == (float)ParticleVisualKind.Casing) angle += (moved - age) * CasingTurns * .5f;
                speed = Vector3.Zero;
            }
            gravity = 0;
        }
        else if (launch != ParticleLaunch.Lying) speed += batch.Drift;
        created = new(new(place, age), new(speed, batch.Life), batch.Tint with { W = alpha }, new(radius, gravity, kind, angle));
        return true;
    }

    private static float Age(in ParticleBatch batch, int particle) => (batch.Options & ParticleBatch.Continuous) != 0
        ? (batch.Elapsed + particle * batch.Life / batch.Count) % batch.Life
        : batch.Elapsed - batch.Delay - particle * batch.Stagger - (batch.Trail > 0 ? particle % batch.Trail * batch.TrailSeconds : 0);

    /// <summary>The speed against the wind at which a particle leaves.</summary>
    internal static Vector3 Launch(in ParticleBatch batch, ParticleLaunch launch, float angle, float spread)
    {
        (float sin, float cos) = MathF.SinCos(angle);
        if (launch == ParticleLaunch.Rise)
            return Vector3.Normalize(new Vector3(cos, batch.Rise * (.6f + spread * .6f), sin)) *
                (batch.Speed * (.12f + .88f * Math.Clamp((spread - SmallestSpread) / .7f, 0, 1)));
        Vector3 direction = launch switch
        {
            ParticleLaunch.Dust => new(cos, .08f + spread * .12f, sin),
            ParticleLaunch.Plume => new(cos * .18f, 1, sin * .18f),
            ParticleLaunch.Muzzle => Vector3.Transform(new Vector3(cos * .18f, sin * .18f, 1), Rotation(batch)),
            ParticleLaunch.Casing => Vector3.Transform(new Vector3(1, .4f + spread * .3f, sin * .1f), Rotation(batch)),
            _ => new(cos, .2f + spread, sin)
        };
        // Speed is a magnitude limit, also used by conservative culling/fill estimates.
        return Vector3.Normalize(direction) * (batch.Speed * (.4f + spread * .6f));
    }

    private static Quaternion Rotation(in ParticleBatch batch) => new(batch.Turn.X, batch.Turn.Y, batch.Turn.Z, batch.Turn.W);

    /// <summary>Way from the origin after a time in the air. Air resistance slows a particle down to the speed of the wind.</summary>
    internal static Vector3 Flight(in ParticleBatch batch, Vector3 launch, float time)
    {
        float reached = Reached(batch.Drag, time);
        float fallen = batch.Drag > 0 ? (time - reached) / batch.Drag : .5f * time * time;
        return batch.Drift * time + launch * reached + new Vector3(0, batch.Gravity * fallen, 0);
    }

    private static Vector3 Velocity(in ParticleBatch batch, Vector3 launch, float time) =>
        batch.Drift + launch * MathF.Exp(-batch.Drag * time) + new Vector3(0, batch.Gravity * Reached(batch.Drag, time), 0);

    private static float Reached(float drag, float time) => drag > 0 ? (1 - MathF.Exp(-drag * time)) / drag : time;

    private static float Above(in ParticleBatch batch, Vector3 place, ParticleHeights ground) => place.Y - ground.Sample(place.X, place.Z).W - batch.Radius * .5f;

    /// <summary>The moment at which a falling particle meets the ground, or infinity.</summary>
    private static float Landing(in ParticleBatch batch, Vector3 origin, Vector3 launch, ParticleHeights ground)
    {
        float step = batch.Life / FlightSteps;
        Vector3 last = origin;
        for (int i = 1; i <= FlightSteps; i++)
        {
            Vector3 place = origin + Flight(batch, launch, i * step);
            if (place.Y < last.Y && Above(batch, place, ground) < 0)
            {
                float low = (i - 1) * step, high = i * step;
                for (int refine = 0; refine < Refinements; refine++)
                {
                    float middle = (low + high) * .5f;
                    if (Above(batch, origin + Flight(batch, launch, middle), ground) < 0) high = middle; else low = middle;
                }
                return low;
            }
            last = place;
        }
        return float.PositiveInfinity;
    }

    /// <summary>One short jump after the first contact. Then the particle stays where it is.</summary>
    private static Vector3 Rebound(in ParticleBatch batch, Vector3 origin, Vector3 launch, float landed, float age, ParticleHeights ground, out float moved)
    {
        Vector3 start = origin + Flight(batch, launch, landed), speed = Velocity(batch, launch, landed);
        Vector4 sample = ground.Sample(start.X, start.Z);
        Vector3 normal = new(sample.X, sample.Y, sample.Z);
        start.Y = MathF.Max(start.Y, sample.W + batch.Radius * .5f);
        float into = Vector3.Dot(speed, normal);
        speed = (speed - normal * into) * Slide - normal * (MathF.Min(into, 0) * Bounce);
        float step = batch.Life / FlightSteps, time = age - landed;
        moved = age;
        float low = 0;
        for (int i = 1; i <= FlightSteps && low < time; i++)
        {
            float high = i * step;
            if (Above(batch, Jump(high), ground) < 0)
            {
                for (int refine = 0; refine < Refinements; refine++)
                {
                    float middle = (low + high) * .5f;
                    if (Above(batch, Jump(middle), ground) < 0) high = middle; else low = middle;
                }
                if (low < time) { moved = landed + low; return Jump(low); }
                break;
            }
            low = high;
        }
        return Jump(time);

        Vector3 Jump(float seconds) => start + speed * seconds + new Vector3(0, -4.9f * seconds * seconds, 0);
    }
}
