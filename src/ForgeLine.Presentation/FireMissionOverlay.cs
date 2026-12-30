using System.Globalization;
using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>Draws where the rounds of the selected artillery can come down while the player aims a fire mission.</summary>
public static class FireMissionOverlay
{
    private const int Segments = 40;
    private static readonly Vector4 Seen = new(1, .72f, .18f, .95f), Unseen = new(1, .4f, .15f, .95f);

    /// <summary>The largest scatter among the selected guns, smaller where the player sees the ground and next to a marked enemy. 0 without guns.</summary>
    public static float ScatterMeters(PresentationSnapshot? snapshot, Vector3 target)
    {
        if (snapshot?.PlayerActions?.Tactical is not { Artillery.Count: > 0 } tactical) return 0;
        bool seen = Sees(snapshot.Intelligence, target);
        float marked = snapshot.Marks.Covers(target) ? TargetMarker.ScatterFactor : 1;
        return marked * tactical.Artillery.Max(gun => seen ? gun.ObservedScatterMeters : gun.ScatterMeters);
    }

    public static void DrawPreview(DebugDraw draw, ITerrainQuery terrain, PresentationSnapshot? snapshot, Vector3 target)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(terrain);
        float radius = ScatterMeters(snapshot, target);
        if (radius <= 0) return;
        Vector4 color = Sees(snapshot!.Intelligence, target) ? Seen : Unseen;
        for (int index = 0; index < Segments; index++) draw.Line(Point(index, radius), Point(index + 1, radius), color);
        draw.Label(Point(Segments / 4, radius + 5), string.Create(CultureInfo.InvariantCulture, $"{HudText.Get("Aim.Spread")} {radius:0} m"), color);

        Vector3 Point(int index, float distance)
        {
            (float sin, float cos) = MathF.SinCos(index % Segments / (float)Segments * MathF.Tau);
            float x = target.X + cos * distance, z = target.Z + sin * distance;
            return new(x, (terrain.TrySampleHeight(x, z, out float height) ? height : target.Y) + .3f, z);
        }
    }

    // The cells are the rows of a rectangle, one after the other.
    internal static bool Sees(FactionIntelligenceSnapshot? known, Vector3 place)
    {
        if (known is not { Cells: { Count: > 0 } cells }) return false;
        VisibilityCellCoordinate first = cells[0].Cell, last = cells[^1].Cell;
        int x = (int)MathF.Floor(place.X / known.CellSizeMeters), z = (int)MathF.Floor(place.Z / known.CellSizeMeters);
        return x >= first.X && x <= last.X && z >= first.Z && z <= last.Z &&
            cells[(z - first.Z) * (last.X - first.X + 1) + x - first.X] is { State: IntelligenceState.Visible } cell && cell.Cell.X == x && cell.Cell.Z == z;
    }
}
