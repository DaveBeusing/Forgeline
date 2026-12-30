using System.Numerics;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

public static class BuildingConstructionDebugVisualization
{
    public static void DrawPreview(
        DebugDraw debugDraw,
        in BuildingPlacementPreview preview,
        Vector4 validColor,
        Vector4 invalidColor,
        bool label = true)
    {
        ArgumentNullException.ThrowIfNull(debugDraw);

        Vector4 color = preview.IsValid
            ? validColor
            : invalidColor;

        DrawOutline(debugDraw, preview.Bounds, color);
        if (preview.GridEnvelope is ForgeLine.World.AxisAlignedBounds reserved)
        {
            // A shallow outline shows reserved cells without expanding the mesh.
            var outline = new ForgeLine.World.AxisAlignedBounds(
                new(reserved.Minimum.X, preview.GroundPosition.Y + 0.05f, reserved.Minimum.Z),
                new(reserved.Maximum.X, preview.GroundPosition.Y + 0.12f, reserved.Maximum.Z));
            debugDraw.Box(outline, new Vector4(color.X, color.Y, color.Z, color.W * 0.65f));
        }
        if (preview.ConveyorPorts.Count > 0)
        {
            foreach (BuildingConveyorSocket physical in preview.ConveyorPorts)
                ConveyorNetworkOverlay.DrawAdaptableSocket(debugDraw, physical.Socket.Position, !preview.IsValid);
        }
        else
        {
            if (preview.ConveyorInput is { } input) ConveyorNetworkOverlay.DrawSocket(debugDraw, input.Position, input.Facing, true);
            if (preview.ConveyorOutput is { } output) ConveyorNetworkOverlay.DrawSocket(debugDraw, output.Position, output.Facing, false);
        }
        if (preview.LoadingCorridor is ForgeLine.World.AxisAlignedBounds corridor)
        {
            var outline = new ForgeLine.World.AxisAlignedBounds(
                new(corridor.Minimum.X, preview.GroundPosition.Y + 0.1f, corridor.Minimum.Z),
                new(corridor.Maximum.X, preview.GroundPosition.Y + 0.3f, corridor.Maximum.Z));
            debugDraw.Box(outline, color);
            debugDraw.Label(outline.Center, "LOADING LANE - KEEP CLEAR", color);
            Vector3 facing = Vector3.Transform(Vector3.UnitZ, BuildingFootprint.GetRotation(preview.Orientation));
            Vector3 side = Vector3.Cross(Vector3.UnitY, facing);
            Vector3 half = (outline.Maximum - outline.Minimum) / 2;
            Vector3 gate = outline.Center + facing * (MathF.Abs(facing.X) * half.X + MathF.Abs(facing.Z) * half.Z);
            ConveyorNetworkOverlay.DrawSocket(debugDraw, gate - side * 1.5f, facing, true, "CARGO IN");
            ConveyorNetworkOverlay.DrawSocket(debugDraw, gate + side * 1.5f, facing, false, "CARGO OUT");
        }

        if (!preview.IsValid)
        {
            RtsWorldMarkerVisualization.DrawInvalidFootprint(
                debugDraw,
                preview.Bounds,
                invalidColor);
        }

        if (!label) return;

        // The bar at the edge says the same, but the player looks at the place.
        string state = preview.IsValid ? string.Empty : ": " + HudText.Get(PlayerActionDockHudModel.ResolvePlacementFailureLabel(preview.Failure));

        debugDraw.Label(
            preview.Bounds.Center +
            new Vector3(0.0f, preview.Bounds.Extents.Y + 2.0f, 0.0f),
            HudText.Get(preview.DisplayName) + state,
            color);
    }

    // The whole outline on the ground and only the corners above it, so that the ground inside stays visible.
    private static void DrawOutline(DebugDraw draw, in ForgeLine.World.AxisAlignedBounds bounds, Vector4 color)
    {
        Vector3 low = bounds.Minimum, high = bounds.Maximum;
        Vector3 arm = (high - low) * .22f;
        for (int corner = 0; corner < 4; corner++)
        {
            float x = corner is 0 or 3 ? low.X : high.X, z = corner < 2 ? low.Z : high.Z;
            float nextX = corner < 2 ? high.X : low.X, nextZ = corner is 1 or 2 ? high.Z : low.Z;
            float inX = x == low.X ? arm.X : -arm.X, inZ = z == low.Z ? arm.Z : -arm.Z;
            Vector3 foot = new(x, low.Y, z), top = new(x, high.Y, z);
            draw.Line(foot, new(nextX, low.Y, nextZ), color);
            draw.Line(foot, foot + Vector3.UnitY * arm.Y, color);
            draw.Line(top, top - Vector3.UnitY * arm.Y, color);
            draw.Line(top, top + Vector3.UnitX * inX, color);
            draw.Line(top, top + Vector3.UnitZ * inZ, color);
        }
    }

    /// <summary>Draws every segment of a planned line. A warning is written at its end.</summary>
    public static void DrawLine(
        DebugDraw debugDraw,
        RtsFortificationLineController line,
        Vector4 validColor,
        Vector4 warningColor,
        Vector4 invalidColor)
    {
        ArgumentNullException.ThrowIfNull(debugDraw);
        ArgumentNullException.ThrowIfNull(line);
        if (line.Segments.Count == 0) return;

        Vector4 color = line.Impact.HasWarning ? warningColor : validColor;
        foreach (BuildingPlacementPreview segment in line.Segments)
            DrawPreview(debugDraw, segment, color, invalidColor, label: false);
        if (line.Impact.HasWarning)
            debugDraw.Label(line.Segments[^1].Bounds.Center + new Vector3(0, line.Segments[^1].Bounds.Extents.Y + 2, 0),
                RtsFortificationLineController.Warning(line.Impact), warningColor);
    }

    public static void DrawConstructionSites(
        DebugDraw debugDraw,
        BuildingConstructionDebugSnapshot snapshot,
        Vector4 constructionColor,
        Vector4 completedColor,
        int maximumSites = 128,
        int maximumCompleted = 64,
        int maximumLabels = 32)
    {
        ArgumentNullException.ThrowIfNull(debugDraw);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumSites);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumCompleted);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumLabels);

        int siteCount = Math.Min(snapshot.Sites.Count, maximumSites);
        int labels = 0;

        for (int index = 0; index < siteCount; index++)
        {
            ConstructionSiteReadModel site = snapshot.Sites[index];
            debugDraw.Box(site.Bounds, constructionColor);

            if (labels >= maximumLabels)
            {
                continue;
            }

            debugDraw.Label(
                site.Bounds.Center +
                new Vector3(0.0f, site.Bounds.Extents.Y + 2.0f, 0.0f),
                $"{site.BuildingKey} {site.Progress * 100.0f:F0}% ({site.ProgressTicks}/{site.RequiredTicks})",
                constructionColor);
            labels++;
        }

        int completedCount = Math.Min(
            snapshot.CompletedBuildings.Count,
            maximumCompleted);

        for (int index = 0; index < completedCount; index++)
        {
            CompletedBuildingReadModel building =
                snapshot.CompletedBuildings[index];
            debugDraw.Box(building.Bounds, completedColor);

            if (labels >= maximumLabels)
            {
                continue;
            }

            debugDraw.Label(
                building.Bounds.Center +
                new Vector3(0.0f, building.Bounds.Extents.Y + 2.0f, 0.0f),
                $"{building.BuildingKey} ACTIVE",
                completedColor);
            labels++;
        }
    }
}
