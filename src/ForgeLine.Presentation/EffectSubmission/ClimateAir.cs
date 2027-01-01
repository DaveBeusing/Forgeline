using System.Numerics;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation.EffectSubmission;

/// <summary>
/// What falls around the camera: snow, rain or leaves, and in winter white breath behind every engine. All of it follows
/// from the time alone, so nothing is stored between two pictures. The number of pieces stays the same at every distance.
/// </summary>
internal sealed class ClimateAir(ParticleQuality quality, SceneLightingSettings lighting, bool leaves)
{
    internal const int MaximumEngines = 48, PuffsPerEngine = 3;
    /// <summary>Leaves are far fewer than flakes.</summary>
    private const int LeafShare = 5;
    /// <summary>The longest life that a particle may have, and an age at which it is no longer fading in. Against such a life the
    /// turn of a leaf is short, so it looks the same all the time.</summary>
    private const float LeafSeconds = 15, LeafAge = 1.5f;
    private const float BoxMeters = 36, AheadMeters = 20, FlakePixels = .0014f, LeafPixels = .005f, PuffSeconds = 1.8f, EngineReachMeters = 260;
    /// <summary>Kinds of the particle shader: a small lump, a soft puff, a line and a thin piece that tumbles.</summary>
    private const float FlakeVisual = 7, PuffVisual = 0, LineVisual = 11, PieceVisual = 14;
    private static readonly Vector3 SnowFall = new(1.1f, -2.3f, .6f), RainFall = new(3.2f, -17, 1.4f), LeafFall = new(2.4f, -1.1f, 1.1f);
    private static readonly Vector3[] LeafColors = [new(.42f, .20f, .05f), new(.50f, .33f, .07f), new(.30f, .11f, .04f), new(.36f, .27f, .10f)];

    private readonly Vector3 _light = (lighting.AmbientColor * lighting.AmbientIntensity +
        lighting.DirectionalColor * (lighting.DirectionalIntensity * MathF.Max(0, Vector3.Normalize(lighting.DirectionToLight).Y) / MathF.PI)) * .85f;
    private readonly GraphicsParticle[] _particles = new GraphicsParticle[CapacityOf(quality, lighting, leaves)];
    private double _seconds;
    private int _count;

    /// <summary>The Low preset leaves everything out.</summary>
    internal static int CapacityOf(ParticleQuality quality, in SceneLightingSettings lighting, bool leaves) => PiecesOf(quality) is var pieces and > 0
        ? (lighting.Snow > 0 ? pieces + MaximumEngines * PuffsPerEngine : 0) + (lighting.Rain ? pieces : 0) + (leaves ? pieces / LeafShare : 0) : 0;

    private static int PiecesOf(ParticleQuality quality) => quality switch
    { ParticleQuality.Medium => 350, ParticleQuality.High => 650, ParticleQuality.Ultra => 1000, _ => 0 };

    internal ReadOnlySpan<GraphicsParticle> Particles => _particles.AsSpan(0, _count);

    internal void Prepare(PresentationSnapshot? snapshot, RtsCamera camera, double seconds)
    {
        _count = 0;
        if (_particles.Length == 0) return;
        _seconds += seconds;
        if (snapshot is not null && lighting.Snow > 0) AddBreath(snapshot, camera);
        int pieces = PiecesOf(quality);
        if (leaves) Add(LeafVisualOf, pieces / LeafShare, LeafFall, 1.1f, camera);
        if (lighting.Snow > 0) Add(FlakeOf, pieces, SnowFall, .35f, camera);
        if (lighting.Rain) Add(DropOf, pieces, RainFall, 0, camera);
    }

    private delegate GraphicsParticle Piece(int index, Vector3 place, float depth, float alpha, float phase);

    private GraphicsParticle FlakeOf(int index, Vector3 place, float depth, float alpha, float phase) =>
        new(new(place, 1), new(0, 0, 0, 10), new(_light, alpha * .85f), new(depth * FlakePixels * (.7f + .8f * Random(index, 7)), 0, FlakeVisual, phase));

    private GraphicsParticle DropOf(int index, Vector3 place, float depth, float alpha, float phase) =>
        new(new(place, .1f), new(Vector3.Normalize(RainFall) * (.9f + .8f * Random(index, 7)), 1), new(_light * .8f, alpha * .34f), new(depth * .0011f, 0, LineVisual, phase));

    private GraphicsParticle LeafVisualOf(int index, Vector3 place, float depth, float alpha, float phase) =>
        new(new(place, LeafAge + (float)((_seconds * .11 + phase) % 1) * MathF.Tau * 2 / 18), new(0, 0, 0, LeafSeconds), new(_light * LeafColors[index % LeafColors.Length] * 1.6f, alpha),
            new(MathF.Max(.06f, depth * LeafPixels), 0, PieceVisual, phase));

    private void Add(Piece piece, int count, Vector3 fall, float swayMeters, RtsCamera camera)
    {
        CameraMatrices matrices = camera.GetMatrices(16, 9);
        Vector3 ahead = -new Vector3(matrices.View.M13, matrices.View.M23, matrices.View.M33), middle = camera.Position + ahead * AheadMeters;
        float time = (float)(_seconds % 3600);
        for (int index = count; index > 0; index--)
        {
            var place = new Vector3(Random(index, 1), Random(index, 2), Random(index, 3)) * BoxMeters;
            float phase = Random(index, 4) * MathF.Tau, sway = time * (.7f + Random(index, 5));
            place += fall * time * (.75f + .5f * Random(index, 6)) + new Vector3(MathF.Sin(sway + phase), 0, MathF.Cos(sway * .8f + phase)) * swayMeters;
            // The box follows the camera, and what leaves it comes back on the other side.
            place = middle + new Vector3(Wrap(place.X - middle.X), Wrap(place.Y - middle.Y), Wrap(place.Z - middle.Z));
            float depth = Vector3.Dot(place - camera.Position, ahead), alpha = Math.Clamp((1 - Vector3.Distance(place, middle) / (BoxMeters / 2)) * 4, 0, 1);
            if (depth >= 1.5f && alpha > 0) _particles[_count++] = piece(index, place, depth, alpha, phase);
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
