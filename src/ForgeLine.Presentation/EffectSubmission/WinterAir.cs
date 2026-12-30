using System.Numerics;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation.EffectSubmission;

/// <summary>
/// Falling snow around the camera and white breath behind every engine. Both follow from the time alone, so nothing is
/// stored between two pictures. The number of flakes stays the same at every distance.
/// </summary>
internal sealed class WinterAir(ParticleQuality quality, SceneLightingSettings lighting)
{
    internal const int MaximumEngines = 48, PuffsPerEngine = 3;
    private const float BoxMeters = 36, AheadMeters = 20, FlakePixels = .0014f, PuffSeconds = 1.8f, EngineReachMeters = 260;
    /// <summary>Kinds of the particle shader: a small lump and a soft puff.</summary>
    private const float FlakeVisual = 7, PuffVisual = 0;
    private static readonly Vector3 Fall = new(1.1f, -2.3f, .6f);

    private readonly Vector3 _light = (lighting.AmbientColor * lighting.AmbientIntensity +
        lighting.DirectionalColor * (lighting.DirectionalIntensity * MathF.Max(0, Vector3.Normalize(lighting.DirectionToLight).Y) / MathF.PI)) * .85f;
    private readonly GraphicsParticle[] _particles = new GraphicsParticle[CapacityOf(quality)];
    private double _seconds;
    private int _count;

    /// <summary>The Low preset leaves both out.</summary>
    internal static int CapacityOf(ParticleQuality quality) => FlakesOf(quality) is var flakes and > 0 ? flakes + MaximumEngines * PuffsPerEngine : 0;

    private static int FlakesOf(ParticleQuality quality) => quality switch
    { ParticleQuality.Medium => 350, ParticleQuality.High => 650, ParticleQuality.Ultra => 1000, _ => 0 };

    internal ReadOnlySpan<GraphicsParticle> Particles => _particles.AsSpan(0, _count);

    internal void Prepare(PresentationSnapshot? snapshot, RtsCamera camera, double seconds)
    {
        _count = 0;
        if (_particles.Length == 0) return;
        _seconds += seconds;
        if (snapshot is not null) AddBreath(snapshot, camera);
        CameraMatrices matrices = camera.GetMatrices(16, 9);
        Vector3 ahead = -new Vector3(matrices.View.M13, matrices.View.M23, matrices.View.M33), middle = camera.Position + ahead * AheadMeters;
        Vector3 moved = Fall * (float)(_seconds % 3600);
        for (int index = FlakesOf(quality); index > 0; index--)
        {
            var place = new Vector3(Random(index, 1), Random(index, 2), Random(index, 3)) * BoxMeters;
            float phase = Random(index, 4) * MathF.Tau, sway = (float)(_seconds % 3600) * (.7f + Random(index, 5));
            place += moved * (.75f + .5f * Random(index, 6)) + new Vector3(MathF.Sin(sway + phase), 0, MathF.Cos(sway * .8f + phase)) * .35f;
            // The box follows the camera, and a flake that leaves it comes back on the other side.
            place = middle + new Vector3(Wrap(place.X - middle.X), Wrap(place.Y - middle.Y), Wrap(place.Z - middle.Z));
            float depth = Vector3.Dot(place - camera.Position, ahead);
            if (depth < 1.5f) continue;
            float edge = Vector3.Distance(place, middle) / (BoxMeters / 2);
            float alpha = Math.Clamp((1 - edge) * 4, 0, 1) * .85f;
            if (alpha <= 0) continue;
            _particles[_count++] = new(new(place, 1), new(0, 0, 0, 10), new(_light, alpha), new(depth * FlakePixels * (.7f + .8f * Random(index, 7)), 0, FlakeVisual, phase));
        }

        static float Wrap(float value) => value - MathF.Floor(value / BoxMeters + .5f) * BoxMeters;
    }

    private void AddBreath(PresentationSnapshot snapshot, RtsCamera camera)
    {
        int engines = 0;
        foreach (ref readonly InstanceCore instance in snapshot.Instances.Cores)
        {
            if (!GroundCoverTraces.IsVehicle(instance) || instance.UnitFeature.IsWreck ||
                Vector3.DistanceSquared(instance.Transform.Position, camera.Position) > EngineReachMeters * EngineReachMeters) continue;
            RenderTransform place = instance.Transform;
            Vector3 back = Vector3.Transform(-Vector3.UnitZ, place.Rotation);
            Vector3 pipe = place.Position + back * (MathF.Abs(place.Scale.Z) * .46f) + Vector3.UnitY * MathF.Min(1.3f, MathF.Abs(place.Scale.Y) * .5f);
            for (int puff = 0; puff < PuffsPerEngine; puff++)
            {
                float own = Random((int)instance.Entity.Index + 1, 8), age = (float)((_seconds / PuffSeconds + own + puff / (float)PuffsPerEngine) % 1) * PuffSeconds;
                Vector3 drift = back * .5f + new Vector3(.45f, .55f, .2f);
                _particles[_count++] = new(new(pipe, age), new(drift, PuffSeconds), new(_light, .30f), new(.45f, 0, PuffVisual, own * MathF.Tau + puff));
            }
            if (++engines == MaximumEngines) return;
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
