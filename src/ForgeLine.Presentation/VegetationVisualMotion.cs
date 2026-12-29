using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

internal static class VegetationVisualMotion
{
    internal const float MaximumAngle = .025f;

    internal static bool Applies(in RenderInstance instance) =>
        instance.WorldFeature.Kind == WorldPresentationKind.Vegetation &&
        instance.WorldFeature.Visual is WorldVisualId.VegetationConifer or WorldVisualId.VegetationScrub or WorldVisualId.VegetationGrassClump or WorldVisualId.VegetationBroadleaf;

    /// <summary>The wind repeats every eight seconds. Trees and ground cover share it.</summary>
    internal static float Time(double presentationSeconds) => (float)(presentationSeconds % 8) * (MathF.Tau / 8);

    internal static AxisAlignedBounds CullingBounds(in RenderInstance instance)
    {
        if (!Applies(instance)) return SkinPresentationBounds.Resolve(instance);
        AxisAlignedBounds bounds = PresentationBounds.ResolveAxisAlignedBounds(instance);
        // Authored vegetation spans local Y=0..1, with its root at the origin.
        Vector3 center = Vector3.Transform(new Vector3(0, .5f, 0), instance.Transform.ToMatrix());
        Vector3 extents = PresentationBounds.ResolveWorldAxisAlignedHalfExtents(instance);
        // Bound the full sweep around the local ground pivot without changing selection/collision bounds.
        float sweep = Vector3.Abs(instance.Transform.Scale).Length() * MaximumAngle;
        return new(Vector3.Min(bounds.Minimum, center - extents) - new Vector3(sweep),
            Vector3.Max(bounds.Maximum, center + extents) + new Vector3(sweep));
    }

    internal static Matrix4x4 Transform(in RenderInstance instance, float projectedDiameter, double presentationSeconds)
    {
        if (!double.IsFinite(presentationSeconds) || presentationSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(presentationSeconds));
        if (!Applies(instance) || !float.IsFinite(projectedDiameter) || projectedDiameter <= 18)
            return instance.Transform.ToMatrix();
        float fade = Math.Clamp((projectedDiameter - 18) / 54, 0, 1);
        fade = fade * fade * (3 - 2 * fade);
        float phase = Phase(instance);
        float time = Time(presentationSeconds);
        float angle = Amplitude(instance) * fade * (MathF.Sin(time + phase) + .25f * MathF.Sin(2 * time + phase));
        Matrix4x4 bend = Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1, 0, .6f)), angle);
        return bend * instance.Transform.ToMatrix();
    }

    /// <summary>
    /// The same movement taken apart for the graphics card: angle = fade * dot(share, wind). The third value is the size
    /// that <see cref="ScreenSpaceLod"/> looks at. It is zero for everything that never sways.
    /// </summary>
    internal static Vector3 Share(in RenderInstance instance)
    {
        if (!Applies(instance)) return Vector3.Zero;
        float radius = PresentationBounds.ResolveLocalHalfExtents(instance).Length(), phase = Phase(instance);
        return float.IsFinite(radius) && radius > 0 ? new(Amplitude(instance) * MathF.Cos(phase), Amplitude(instance) * MathF.Sin(phase), radius) : Vector3.Zero;
    }

    /// <summary>The wind of a moment for all plants. Without a time nothing moves.</summary>
    internal static Vector2 Wind(double? presentationSeconds)
    {
        if (presentationSeconds is not { } seconds) return Vector2.Zero;
        float time = Time(seconds);
        return new(MathF.Sin(time) + .25f * MathF.Sin(2 * time), MathF.Cos(time) + .25f * MathF.Cos(2 * time));
    }

    private static float Amplitude(in RenderInstance instance) => instance.WorldFeature.Visual switch
    {
        WorldVisualId.VegetationConifer or WorldVisualId.VegetationBroadleaf => .008f,
        WorldVisualId.VegetationScrub => .012f,
        _ => .02f
    };

    private static float Phase(in RenderInstance instance) =>
        MathF.Sin(instance.Transform.Position.X * .017f + instance.Transform.Position.Z * .023f) * MathF.PI;
}
