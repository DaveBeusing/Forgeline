using System.Numerics;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>
/// The short fall between a standing building and its wreck. It moves a copy of the last visible model;
/// the simulation has already replaced the building with its wreck.
/// </summary>
internal static class BuildingCollapse
{
    /// <summary>Simultaneous collapses; further buildings go straight to the wreck.</summary>
    internal const int MaximumActive = 32;

    /// <summary>Larger buildings take longer to come down.</summary>
    internal static float DurationSeconds(in RenderTransform standing) =>
        Math.Clamp(1 + Size(standing) * .055f, 1.2f, 3);

    internal static float Size(in RenderTransform standing) =>
        MathF.Max(MathF.Abs(standing.Scale.Y), MathF.Max(MathF.Abs(standing.Scale.X), MathF.Abs(standing.Scale.Z)));

    /// <summary>Pose after the given share of the duration. The building ends completely below its own ground level.</summary>
    internal static RenderTransform Evaluate(BuildingId building, in RenderTransform standing, float progress)
    {
        progress = float.IsFinite(progress) ? Math.Clamp(progress, 0, 1) : 1;
        float height = MathF.Abs(standing.Scale.Y);
        float fall = progress * progress, lean = 0;
        Vector3 axis = Vector3.UnitX;
        if (building == BuildingIds.CommandCore)
        {
            // The heavy core drops onto its lower floors, holds for a moment and then gives way.
            fall = progress < .5f ? .32f * Smooth(progress / .38f) : .32f + .68f * MathF.Pow((progress - .5f) * 2, 2);
            lean = .05f * Smooth((progress - .5f) * 2);
            axis = new(.7071f, 0, .7071f);
        }
        else if (building == BuildingIds.PowerPlant)
        {
            // Tall and narrow parts tip over before the base sinks.
            fall = progress * progress * progress;
            lean = .26f * progress * progress;
            axis = Vector3.UnitZ;
        }
        else if (building == BuildingIds.VehicleFactory)
        {
            // The long hall caves in from the door end.
            lean = .16f * Smooth(progress * 1.4f);
        }
        else lean = .07f * progress * progress;

        float tremor = MathF.Sin(progress * 55) * (1 - progress) * MathF.Min(.18f, height * .015f);
        Vector3 position = standing.Position + new Vector3(tremor, -fall * (height * 1.15f + Reach(standing, lean)), 0);
        return standing with
        {
            Position = position,
            Rotation = Quaternion.Normalize(standing.Rotation * Quaternion.CreateFromAxisAngle(axis, lean))
        };
    }

    /// <summary>Point on the edge of the building where the given dust burst starts.</summary>
    internal static Vector3 DustPoint(in RenderTransform standing, int index)
    {
        // The golden angle spreads any number of bursts evenly around the building.
        float angle = index * 2.39996f;
        Vector3 local = new(MathF.Cos(angle) * MathF.Abs(standing.Scale.X) * .5f, 0, MathF.Sin(angle) * MathF.Abs(standing.Scale.Z) * .5f);
        Vector3 point = standing.Position + Vector3.Transform(local, standing.Rotation);
        point.Y = standing.Position.Y - MathF.Abs(standing.Scale.Y) * .5f + .3f;
        return point;
    }

    /// <summary>Dust bursts over the whole collapse, from two for a small depot to eight for the largest hall.</summary>
    internal static int DustBursts(in RenderTransform standing) => Math.Clamp((int)(Size(standing) / 3.5f), 2, 8);

    // A leaning box reaches higher at one side; sink it by that much more.
    private static float Reach(in RenderTransform standing, float lean) =>
        MathF.Sin(MathF.Abs(lean)) * MathF.Max(MathF.Abs(standing.Scale.X), MathF.Abs(standing.Scale.Z)) * .5f;

    private static float Smooth(float value)
    {
        value = Math.Clamp(value, 0, 1);
        return value * value * (3 - 2 * value);
    }
}
