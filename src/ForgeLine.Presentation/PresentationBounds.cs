using System.Numerics;
using ForgeLine.World;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

public static class PresentationBounds
{
    private static readonly Vector3 MinimumHalfExtents =
        new(
            0.05f);

    public static Vector3 ResolveLocalHalfExtents(
        in RenderInstance instance)
    {
        if (instance.ConveyorFeature.IsSpecified)
        {
            var (lo,hi)=ConveyorGeometry.LocalBounds(instance.ConveyorFeature.Placement.Module);
            return (hi-lo)*instance.ConveyorFeature.Placement.LocalScale/2;
        }
        return ResolveLocalHalfExtents(instance.Transform.Scale, instance.UnitFeature);
    }

    internal static Vector3 ResolveLocalHalfExtents(Vector3 scale, in UnitFeaturePresentationMetadata unit)
    {
        Vector3 halfExtents = Vector3.Max(Vector3.Abs(scale) * 0.5f, MinimumHalfExtents);
        return unit.IsSpecified ? halfExtents * UnitPresentationCatalog.ResolveReadabilityBoundsScale(unit.Unit) : halfExtents;
    }

    public static Vector3 ResolveWorldAxisAlignedHalfExtents(
        in RenderInstance instance)
    {
        Vector3 local =
            ResolveLocalHalfExtents(
                instance);
        Quaternion rotation =
            ResolveRotation(
                instance.Transform.Rotation);

        Vector3 xAxis =
            Vector3.Transform(
                new Vector3(
                    local.X,
                    0.0f,
                    0.0f),
                rotation);
        Vector3 yAxis =
            Vector3.Transform(
                new Vector3(
                    0.0f,
                    local.Y,
                    0.0f),
                rotation);
        Vector3 zAxis =
            Vector3.Transform(
                new Vector3(
                    0.0f,
                    0.0f,
                    local.Z),
                rotation);

        return Vector3.Abs(
                   xAxis) +
               Vector3.Abs(
                   yAxis) +
               Vector3.Abs(
                   zAxis);
    }

    public static AxisAlignedBounds ResolveAxisAlignedBounds(
        in RenderInstance instance)
    {
        if (instance.Decoration.IsSpecified)
        {
            float radius = Vector3.Abs(instance.Transform.Scale).Length() * (1 + VegetationVisualMotion.MaximumAngle);
            return new(instance.Transform.Position - new Vector3(radius), instance.Transform.Position + new Vector3(radius));
        }
        if (instance.ConveyorFeature.IsSpecified) return instance.ConveyorFeature.Placement.Bounds;
        Vector3 extents =
            ResolveWorldAxisAlignedHalfExtents(
                instance);

        return new AxisAlignedBounds(
            instance.Transform.Position -
                extents,
            instance.Transform.Position +
                extents);
    }

    public static float ResolveGroundPlaneY(
        in RenderInstance instance) =>
        instance.ConveyorFeature.IsSpecified?
        instance.ConveyorFeature.Placement.Pivot.Y-(instance.ConveyorFeature.Placement.IsSupport?0:instance.ConveyorFeature.Placement.Tier*2):
        instance.Transform.Position.Y -
        MathF.Max(
            MathF.Abs(
                instance.Transform.Scale.Y) *
            0.5f,
            MinimumHalfExtents.Y);

    internal static Quaternion ResolveRotation(
        Quaternion rotation)
    {
        float lengthSquared =
            rotation.LengthSquared();

        if (!float.IsFinite(
                lengthSquared) ||
            lengthSquared <=
            1e-8f)
        {
            return Quaternion.Identity;
        }

        return Quaternion.Normalize(
            rotation);
    }
}
