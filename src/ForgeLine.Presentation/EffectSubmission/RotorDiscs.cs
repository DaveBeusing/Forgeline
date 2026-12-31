using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.Presentation.Squads;
using ForgeLine.Presentation.Vehicles;

namespace ForgeLine.Presentation.EffectSubmission;

/// <summary>
/// The faint discs of fast rotors. They blend with the picture behind them, so they belong to the effects and not to the
/// solid models. Every quality has them, because the single blades are gone at full speed. The ropes of a hovering
/// helicopter are here too, because they move with it.
/// </summary>
internal sealed class RotorDiscs(ParticleQuality quality, ParticleGround? ground)
{
    internal const float Visual = (float)ParticleVisualKind.RotorDisc;
    internal const int MostDiscs = 128;
    // Between the kinds of ParticleVisualKind: a round line from a place to the end of its velocity.
    internal const float RopeVisual = 14.5f;
    private const float RopeRadius = .05f, ThinnestPixels = 1;
    private const float SmallestPixels = 1.5f, Opacity = .72f, BrightestBlade = .03f;
    // The eye sees slow streaks in a rotor that is much faster.
    private const float StreakTurns = .55f;
    private readonly GraphicsParticle[] _particles = new GraphicsParticle[CapacityOf(quality)];
    private int _count;

    internal static int CapacityOf(ParticleQuality quality) => quality == ParticleQuality.Disabled ? 0 : MostDiscs;

    internal ReadOnlySpan<GraphicsParticle> Particles => _particles.AsSpan(0, _count);

    /// <param name="share">The moment between the two last ticks at which the models are drawn.</param>
    internal void Prepare(RenderWorld world, RtsCamera camera, int width, int height, float share)
    {
        _count = 0;
        if (_particles.Length == 0 || world.CurrentSnapshot is not { } snapshot) return;
        CameraMatrices matrices = camera.GetMatrices(width, height);
        ViewFrustum frustum = ViewFrustum.FromViewProjection(matrices.ViewProjection);
        for (int i = 0; i < snapshot.InstanceCount && _count < _particles.Length; i++)
        {
            ref readonly InstanceCore core = ref snapshot.GetCore(i);
            if (core.Motion?.Aircraft.Now is not { Rotor: > 0 } || core.UnitFeature is not { IsSpecified: true } feature ||
                !AircraftTraits.TryGet(feature.Unit, out AircraftTraits traits) || traits.Discs is not { Length: > 0 } discs) continue;
            world.GetInterpolatedInstance(i, share, out RenderInstance instance);
            AircraftPose pose = instance.MechanicalPose.Aircraft;
            Ropes(instance, pose, matrices, height);
            float blur = pose.IsSpecified ? AircraftPose.Blur(pose.Rotor) : 0;
            if (blur <= .02f) continue;
            Vector3 position = instance.Transform.Position, reach = new(traits.RotorMeters * 2);
            if (!frustum.Intersects(new(position - reach, position + reach))) continue;
            Vector3 blade = new(BrightestBlade);
            if (ground is not null && ground.TrySample(position, out ParticleGroundSample below)) blade = Vector3.Min(blade, below.Color * .15f);
            Matrix4x4 hull = pose.Hull(Vector3.One, instance.Transform.Rotation) * Matrix4x4.CreateFromQuaternion(instance.Transform.Rotation) * Matrix4x4.CreateTranslation(position);
            foreach (RotorDisc disc in discs)
            {
                if (_count == _particles.Length) return;
                Vector3 place = Vector3.Transform(disc.Hub, hull);
                float depth = -Vector3.Transform(place, matrices.View).Z;
                if (depth < camera.NearPlane || height * matrices.Projection.M22 / depth * .5f * disc.Radius < SmallestPixels) continue;
                Vector3 axis = Vector3.Normalize(Vector3.TransformNormal(disc.Sideways ? Vector3.UnitX : Vector3.UnitY, hull));
                float turned = (float)Math.IEEERemainder(pose.Turned * StreakTurns * (disc.Sideways ? 1.7 : 1), 1) * MathF.Tau;
                _particles[_count++] = new(new(place, 0), new(axis, 1), new(blade, blur * Opacity), new(disc.Radius, 0, Visual, turned));
            }
        }
    }

    private void Ropes(in RenderInstance instance, in AircraftPose pose, in CameraMatrices matrices, int height)
    {
        Vector3 sling = instance.UnitFeature.Sling;
        if (sling != Vector3.Zero && _count < _particles.Length) Rope(instance.Transform.Position - Vector3.UnitY * UnitFeaturePresentationMetadata.SlingMeters, sling, matrices, height);
        float length = instance.UnitFeature.RopeMeters;
        if (length <= 0) return;
        Matrix4x4 hull = pose.Hull(Vector3.One, instance.Transform.Rotation) * Matrix4x4.CreateFromQuaternion(instance.Transform.Rotation) * Matrix4x4.CreateTranslation(instance.Transform.Position);
        for (int side = -1; side <= 1 && _count < _particles.Length; side += 2)
        {
            Vector3 top = Vector3.Transform(new Vector3(RopeSlide.SideMeters * side, RopeSlide.DoorMeters, RopeSlide.AheadMeters), hull);
            Rope(top, new(0, -length, 0), matrices, height);
        }
    }

    private void Rope(Vector3 top, Vector3 way, in CameraMatrices matrices, int height)
    {
        float depth = MathF.Max(1, -Vector3.Transform(top, matrices.View).Z), pixels = height * matrices.Projection.M22 / depth * .5f * RopeRadius;
        // A rope far away stays a faint line instead of a row of dots.
        float thicker = MathF.Max(1, ThinnestPixels / MathF.Max(.01f, pixels));
        _particles[_count++] = new(new(top, 0), new(way, 1), new(.03f, .027f, .022f, MathF.Max(.5f, 1 / thicker)), new(RopeRadius * thicker, 0, RopeVisual, 0));
    }
}
