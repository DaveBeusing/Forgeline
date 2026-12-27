using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation.RenderSubmission;

/// <summary>
/// Boxes that contain an instance at every moment between two ticks. A sphere bounds every rotation on the way.
/// </summary>
internal static class SweptBounds
{
    // What sways or was scattered pivots at its root, so the full height and the sway count.
    private const float RootedReach = 1 + VegetationVisualMotion.MaximumAngle;

    internal static bool TryResolve(in RenderInstance current, RenderInstance? previous, out AxisAlignedBounds bounds)
    {
        Vector3 start = previous?.Transform.Position ?? current.Transform.Position;
        float radius = RestRadius(current);
        if (previous is { } prior)
            radius = MathF.Max(radius, MathF.Max(RestRadius(current with { Transform = prior.Transform }), RestRadius(prior)));
        Vector3 minimum = Vector3.Min(start, current.Transform.Position) - new Vector3(radius);
        Vector3 maximum = Vector3.Max(start, current.Transform.Position) + new Vector3(radius);
        bool finite = Finite(minimum) && Finite(maximum);
        bounds = finite ? new(minimum, maximum) : default;
        return finite;
    }

    /// <summary>Distance from the position that no part of an instance exceeds in any rotation.</summary>
    internal static float RestRadius(in RenderInstance instance)
    {
        float radius = SkinPresentationBounds.Radius(instance);
        if (instance.ConveyorFeature.IsSpecified)
            radius = MathF.Max(radius, Reach(instance.Transform.Position, instance.ConveyorFeature.Placement.Bounds));
        return instance.Decoration.IsSpecified || VegetationVisualMotion.Applies(instance)
            ? MathF.Max(radius, Vector3.Abs(instance.Transform.Scale).Length() * RootedReach) : radius;
    }

    /// <summary>The same without putting the flat instance together, except for the few kinds that need it.</summary>
    internal static float RestRadius(in InstanceCore core, double clockSeconds)
    {
        if (core.Features.Details is { } details && (details.Field is not null || details.Conveyor.IsSpecified ||
            details.Decoration.IsSpecified || details.World.Kind == ForgeLine.Game.WorldPresentationKind.Vegetation))
            return RestRadius(core.ToInstance(clockSeconds));
        return SkinPresentationBounds.Radius(core.Transform.Scale, core.Motion?.IsInfantry == true, core.Features.Unit);
    }

    internal static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static float Reach(Vector3 position, in AxisAlignedBounds bounds) =>
        Vector3.Max(Vector3.Abs(bounds.Minimum - position), Vector3.Abs(bounds.Maximum - position)).Length();
}
