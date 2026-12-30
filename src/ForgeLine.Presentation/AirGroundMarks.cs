using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Shows above which place something flies: a line down to the ground and a circle where it ends.
/// Contacts only get the circle. Nothing is drawn that the snapshot of the player does not contain.
/// </summary>
public static class AirGroundMarks
{
    private const float LiftMeters = .5f;
    private const float MarkRadiusMeters = 6;

    /// <summary>Radius of the area in which a contact is that was only heard.</summary>
    private const float HeardRadiusMeters = FactionIntelligenceStore.HeardCellMeters * .5f;

    public static void Draw(DebugDraw draw, RenderWorld world, float interpolationAlpha, ITerrainQuery terrain, PlayerId player,
        TacticalDisplaySettings display)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(terrain);
        Vector4 friendly = display.TeamColor(false, UnitHighlights.Friendly), enemy = display.TeamColor(true, UnitHighlights.Enemy);
        if (world.CurrentSnapshot is not { } snapshot) return;
        for (int index = 0; index < snapshot.InstanceCount; index++)
        {
            ref readonly InstanceCore core = ref snapshot.GetCore(index);
            if (!core.UnitFeature.IsAirborne || core.UnitFeature.IsWreck) continue;
            RenderInstance instance = world.GetInterpolatedInstance(index, interpolationAlpha);
            // The client switches the lines off while nothing is selected. A unit in the air always has its mark.
            draw.Enabled = true;
            Vector4 color = instance.Selectable.Owner == player ? friendly : enemy;
            Vector3 position = instance.Transform.Position, ground = OnGround(terrain, position);
            if (position.Y > ground.Y) draw.Line(ground, position, color);
            draw.Circle(ground, MarkRadiusMeters, color, 16);
        }

        if (snapshot.Intelligence is not { } intelligence) return;
        for (int index = 0; index < intelligence.Contacts.Count; index++)
        {
            IntelligenceContact contact = intelligence.Contacts[index];
            if (!contact.IsAir || contact.IsCurrent && contact.State != IntelligenceState.Detected) continue;
            draw.Enabled = true;
            Vector4 color = contact.IsCurrent ? enemy : enemy with { W = enemy.W * .5f };
            // A contact has a rough place and no known height, so there is no line that would claim more.
            draw.Circle(OnGround(terrain, contact.LastKnownPosition), contact.IsHeard ? HeardRadiusMeters : MarkRadiusMeters, color);
        }
    }

    private static Vector3 OnGround(ITerrainQuery terrain, Vector3 position) =>
        position with { Y = (terrain.TrySampleHeight(position.X, position.Z, out float height) ? height : position.Y) + LiftMeters };
}
