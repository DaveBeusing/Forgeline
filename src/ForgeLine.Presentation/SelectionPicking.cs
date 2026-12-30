using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Presentation.Squads;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public static class SelectionPicking
{
    private const float DirectionEpsilon = 1e-6f;
    // A little wider than the body, so that a soldier is easy to click.
    private const float SoldierHalfWidth = .5f, SoldierHeight = 1.8f;

    public static bool TryPick(
        RtsCamera camera,
        RenderWorld world,
        in SelectionFilter filter,
        Vector2 screenPoint,
        int viewportWidth,
        int viewportHeight,
        float interpolationAlpha,
        out EntityId entity,
        bool requireOwnership = true)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(world);

        CameraRay ray = camera.ScreenPointToWorldRay(
            screenPoint,
            viewportWidth,
            viewportHeight);

        float nearestDistance = float.PositiveInfinity;
        EntityId nearest = EntityId.Invalid;

        for (int index = 0; index < world.InstanceCount; index++)
        {
            RenderInstance instance =
                world.GetInterpolatedInstance(index, interpolationAlpha);

            if (!IsSelectable(
                    instance,
                    camera,
                    filter,
                    viewportWidth,
                    viewportHeight,
                    requireOwnership))
            {
                continue;
            }

            if (!TryIntersect(ray, instance, out float distance) ||
                distance >= nearestDistance)
            {
                continue;
            }

            nearestDistance = distance;
            nearest = instance.Entity;
        }

        entity = nearest;
        return entity.IsValid;
    }

    public static bool TryPickInspectable(
        RtsCamera camera,
        RenderWorld world,
        Vector2 screenPoint,
        int viewportWidth,
        int viewportHeight,
        float interpolationAlpha,
        out EntityId entity)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(world);

        CameraRay ray = camera.ScreenPointToWorldRay(
            screenPoint,
            viewportWidth,
            viewportHeight);

        float nearestDistance = float.PositiveInfinity;
        EntityId nearest = EntityId.Invalid;

        for (int index = 0; index < world.InstanceCount; index++)
        {
            RenderInstance instance =
                world.GetInterpolatedInstance(
                    index,
                    interpolationAlpha);

            if ((instance.Visibility & RenderVisibilityMask.World) == 0 ||
                !instance.Mesh.IsValid ||
                !instance.Material.IsValid ||
                !instance.WorldFeature.IsInspectable)
            {
                continue;
            }

            ScreenProjection projection =
                camera.WorldToScreen(
                    instance.Transform.Position,
                    viewportWidth,
                    viewportHeight);
            if (!projection.IsVisible)
            {
                continue;
            }

            var bounds =
                PresentationBounds.ResolveAxisAlignedBounds(
                    instance);

            if (!TryIntersectBounds(
                    ray,
                    bounds.Minimum,
                    bounds.Maximum,
                    out float distance) ||
                distance >= nearestDistance)
            {
                continue;
            }

            nearestDistance = distance;
            nearest = instance.Entity;
        }

        entity = nearest;
        return entity.IsValid;
    }

    public static EntityId[] PickBox(
        RtsCamera camera,
        RenderWorld world,
        in SelectionFilter filter,
        Vector2 firstCorner,
        Vector2 secondCorner,
        int viewportWidth,
        int viewportHeight,
        float interpolationAlpha)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(world);

        Vector2 minimum = Vector2.Min(firstCorner, secondCorner);
        Vector2 maximum = Vector2.Max(firstCorner, secondCorner);
        var result = new List<EntityId>();

        for (int index = 0; index < world.InstanceCount; index++)
        {
            RenderInstance instance =
                world.GetInterpolatedInstance(index, interpolationAlpha);

            if (!IsSelectable(
                    instance,
                    camera,
                    filter,
                    viewportWidth,
                    viewportHeight))
            {
                continue;
            }

            ScreenProjection projection = camera.WorldToScreen(
                instance.Transform.Position,
                viewportWidth,
                viewportHeight);

            Vector2 point = projection.Position;
            if (!Contains(minimum, maximum, point) &&
                !AnySoldierIn(minimum, maximum, instance, camera, viewportWidth, viewportHeight))
            {
                continue;
            }

            result.Add(instance.Entity);
        }

        result.Sort();
        return result.ToArray();
    }

    public static void SelectVisibleUnitType(RtsCamera camera, RenderWorld world, in SelectionFilter filter,
        ForgeLine.Game.UnitId unit, int width, int height, float alpha, SelectionSet selection)
    {
        if (!unit.IsSpecified) return;
        selection.Clear();
        for (int i = 0; i < world.InstanceCount; i++)
        {
            var instance = world.GetInterpolatedInstance(i, alpha);
            if (instance.UnitFeature.Unit == unit && !instance.UnitFeature.IsWreck &&
                (instance.Selectable.Category & ForgeLine.Game.ControllableEntityCategory.Unit) != 0 &&
                IsSelectable(instance, camera, filter, width, height)) selection.Add(instance.Entity);
        }
    }

    private static bool IsSelectable(
        in RenderInstance instance,
        RtsCamera camera,
        in SelectionFilter filter,
        int viewportWidth,
        int viewportHeight,
        bool requireOwnership = true)
    {
        if ((instance.Visibility & RenderVisibilityMask.World) == 0 ||
            !instance.Mesh.IsValid ||
            !instance.Material.IsValid ||
            !(requireOwnership
                ? filter.Allows(instance.Selectable)
                : instance.Selectable.IsSelectable && (instance.Selectable.Category & filter.Categories) != 0))
        {
            return false;
        }

        ScreenProjection projection = camera.WorldToScreen(
            instance.Transform.Position,
            viewportWidth,
            viewportHeight);

        return projection.IsVisible;
    }

    /// <summary>A squad is hit through its middle or through any of its soldiers.</summary>
    private static bool TryIntersect(in CameraRay ray, in RenderInstance instance, out float distance)
    {
        AxisAlignedBounds bounds = PresentationBounds.ResolveAxisAlignedBounds(instance);
        bool hit = TryIntersectBounds(ray, bounds.Minimum, bounds.Maximum, out distance);
        if (!hit) distance = float.PositiveInfinity;
        if (instance.MechanicalPose.Infantry.Soldiers is null) return hit;
        for (int i = 0; i < SquadSoldiers.Count; i++)
        {
            if (!SquadSoldiers.TryLocate(instance, i, out Vector3 feet)) continue;
            if (TryIntersectBounds(ray, feet - new Vector3(SoldierHalfWidth, 0, SoldierHalfWidth), feet + new Vector3(SoldierHalfWidth, SoldierHeight, SoldierHalfWidth), out float near))
            {
                hit = true; distance = MathF.Min(distance, near);
            }
        }
        return hit;
    }

    private static bool AnySoldierIn(Vector2 minimum, Vector2 maximum, in RenderInstance instance, RtsCamera camera, int viewportWidth, int viewportHeight)
    {
        if (instance.MechanicalPose.Infantry.Soldiers is null) return false;
        for (int i = 0; i < SquadSoldiers.Count; i++)
            if (SquadSoldiers.TryLocate(instance, i, out Vector3 feet) &&
                camera.WorldToScreen(feet + new Vector3(0, SoldierHeight / 2, 0), viewportWidth, viewportHeight) is { IsVisible: true } place &&
                Contains(minimum, maximum, place.Position)) return true;
        return false;
    }

    private static bool Contains(Vector2 minimum, Vector2 maximum, Vector2 point) =>
        point.X >= minimum.X && point.X <= maximum.X && point.Y >= minimum.Y && point.Y <= maximum.Y;

    internal static bool TryIntersectBounds(
        in CameraRay ray,
        Vector3 minimum,
        Vector3 maximum,
        out float distance)
    {
        float near = 0.0f;
        float far = float.PositiveInfinity;

        if (!IntersectAxis(
                ray.Origin.X,
                ray.Direction.X,
                minimum.X,
                maximum.X,
                ref near,
                ref far) ||
            !IntersectAxis(
                ray.Origin.Y,
                ray.Direction.Y,
                minimum.Y,
                maximum.Y,
                ref near,
                ref far) ||
            !IntersectAxis(
                ray.Origin.Z,
                ray.Direction.Z,
                minimum.Z,
                maximum.Z,
                ref near,
                ref far))
        {
            distance = default;
            return false;
        }

        distance = near;
        return float.IsFinite(distance) && distance >= 0.0f;
    }

    private static bool IntersectAxis(
        float origin,
        float direction,
        float minimum,
        float maximum,
        ref float near,
        ref float far)
    {
        if (MathF.Abs(direction) <= DirectionEpsilon)
        {
            return origin >= minimum && origin <= maximum;
        }

        float inverse = 1.0f / direction;
        float first = (minimum - origin) * inverse;
        float second = (maximum - origin) * inverse;

        if (first > second)
        {
            (first, second) = (second, first);
        }

        near = MathF.Max(near, first);
        far = MathF.Min(far, second);
        return near <= far;
    }
}
