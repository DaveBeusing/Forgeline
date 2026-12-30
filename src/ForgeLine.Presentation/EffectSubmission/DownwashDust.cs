using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.Presentation.Vehicles;

namespace ForgeLine.Presentation.EffectSubmission;

/// <summary>
/// Dust, snow or spray that runs over the ground away from the place below a rotor. It follows from the time alone, so
/// nothing is stored between two pictures. The Low preset leaves it out.
/// </summary>
internal sealed class DownwashDust(ParticleQuality quality, ParticleGround? ground)
{
    private const float LifeSeconds = 1.5f, SprayLifeSeconds = 1.1f, PuffVisual = 1, WashOff = .06f, DustGain = 1.25f;
    private readonly GraphicsParticle[] _particles = new GraphicsParticle[CapacityOf(quality)];
    private double _seconds;
    private int _count;

    internal static int PuffsOf(ParticleQuality quality) => quality switch
    { ParticleQuality.Medium => 22, ParticleQuality.High => 34, ParticleQuality.Ultra => 48, _ => 0 };

    internal static int CapacityOf(ParticleQuality quality) => PuffsOf(quality) * Downwash.MaximumSources;

    internal ReadOnlySpan<GraphicsParticle> Particles => _particles.AsSpan(0, _count);

    internal void Prepare(ReadOnlySpan<DownwashSource> sources, double seconds)
    {
        _count = 0;
        if (_particles.Length == 0 || ground is null) return;
        _seconds += seconds;
        int puffs = PuffsOf(quality);
        foreach (ref readonly DownwashSource source in sources)
        {
            if (source.Strength < WashOff) continue;
            var middle = new Vector3(source.Place.X, 0, source.Place.Y);
            if (!ground.TrySample(middle, out _)) continue;
            bool water = ground.IsWater(middle);
            float life = water ? SprayLifeSeconds : LifeSeconds, share = MathF.Sqrt(source.Strength);
            for (int puff = 0; puff < puffs; puff++)
            {
                int own = (int)source.Aircraft.Index * 64 + puff;
                double turns = _seconds / life + Random(own, 1);
                float age = (float)(turns - Math.Floor(turns));
                int round = (int)((long)Math.Floor(turns) & 0xFFFF);
                float angle = MathF.Tau * ((puff + Random(own * 31 + round, 2)) / puffs), pace = .75f + .5f * Random(own * 17 + round, 3);
                (float sine, float cosine) = MathF.SinCos(angle);
                // The air leaves the edge of the rotor fast and slows down on its way out.
                float way = source.Radius * (.55f + 1.9f * pace * (1 - (1 - age) * (1 - age)));
                var place = new Vector3(middle.X + sine * way, 0, middle.Z + cosine * way);
                if (!ground.TrySample(place, out ParticleGroundSample below)) continue;
                float radius = source.Radius * (.24f + .36f * age), alpha = MathF.Min(1, age * 3) * share * (water ? .3f : .24f);
                place.Y = below.Height + radius * .4f + source.Radius * .22f * age * age;
                _particles[_count++] = new(new(place, age * life), new(0, 0, 0, life), new(below.Color * (water ? 1.12f : DustGain), alpha), new(radius, 0, PuffVisual, angle + age * .8f));
            }
        }
    }

    private static float Random(int index, int channel)
    {
        uint h = (uint)index * 0x9e3779b1u ^ (uint)channel * 0x85ebca77u;
        h = (h ^ (h >> 15)) * 0x2c1b3c6du;
        h = (h ^ (h >> 12)) * 0x297a2d39u;
        return ((h ^ (h >> 15)) & 0xffffff) / (float)0x1000000;
    }
}
