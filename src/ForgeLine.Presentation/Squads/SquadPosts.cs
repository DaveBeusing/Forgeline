using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation.Squads;

/// <summary>Where one soldier of a squad in a building stands.</summary>
/// <param name="Number">Tells one place of a building from another. 0 is no place.</param>
/// <param name="Look">Direction in radians.</param>
/// <param name="IsRoof">He kneels behind the edge of a roof. Otherwise he stands at a window.</param>
internal readonly record struct SquadPost(int Number, Vector3 Feet, Vector2 Out, float Look, bool IsRoof);

/// <summary>
/// Finds windows and roof edges for the soldiers of a squad in a building. They follow from the building, the place of the
/// squad in it and the direction in which it aims.
/// </summary>
internal static class SquadPosts
{
    private const float Farthest = 13, RoofInset = .55f, SoldierSpacing = 1.6f;
    /// <summary>The sill is this far above the feet, so a rifle at the shoulder looks through the lower half of the window.</summary>
    private const float SillHeight = 1.02f;
    /// <summary>Metres between the outside of the wall and the middle of a soldier.</summary>
    private const float Behind = .22f;
    private const float MostTurn = 1.1f;

    /// <summary>All places that belong to one place of a squad in a building.</summary>
    internal static SquadPost[] Of(HouseWindows? model, float scale, in Stronghold home, int slot, Vector3 squad)
    {
        SolidBox walls = home.Walls;
        int storey = home.StoreyOf(slot), row = slot / home.Storeys, rows = Math.Max(1, (home.Capacity + home.Storeys - 1) / home.Storeys);
        var posts = new List<SquadPost>();
        // The first squad has the highest place in the house: the roof, if one can stand there.
        if (slot == 0 && model?.Roof is { } roof) AddRoof(posts, roof, scale, walls);
        else if (model is { Windows.Length: > 0 })
        {
            // Every window belongs to the floor whose eyes are closest to it.
            float eyes = squad.Y - walls.Bottom - storey * Stronghold.StoreyMeters;
            foreach (HouseWindow window in model.Windows)
            {
                float height = window.Place.Y * scale;
                if (Math.Clamp((int)MathF.Round((height - eyes) / Stronghold.StoreyMeters), 0, home.Storeys - 1) != storey) continue;
                Add(posts, posts.Count + 1, walls, new Vector2(window.Place.X, window.Place.Z) * scale, window.Out, walls.Bottom + height - SillHeight);
            }
        }
        if (posts.Count == 0)
        {
            // Nothing is known about these walls. The flashes of the shots still come out of them.
            for (int side = 0; side < 4; side++)
            {
                Vector2 ahead = side switch { 0 => new(0, 1), 1 => new(1, 0), 2 => new(0, -1), _ => new(-1, 0) };
                float wall = side % 2 == 0 ? walls.Half.Y : walls.Half.X, half = side % 2 == 0 ? walls.Half.X : walls.Half.Y;
                for (int i = 0; i < 4; i++)
                {
                    float along = ((i + .5f) / 2 - 1) * half * .8f;
                    Add(posts, posts.Count + 1, walls, ahead * (wall - 1) + (side % 2 == 0 ? new Vector2(along, 0) : new Vector2(0, along)), ahead, squad.Y - 1);
                }
            }
        }

        // Two squads on one floor share it along the longer side.
        bool wide = walls.Half.X >= walls.Half.Y;
        if (rows > 1)
        {
            float half = wide ? walls.Half.X : walls.Half.Y;
            List<SquadPost> own = posts.FindAll(post =>
            {
                Vector2 local = walls.ToPlan(new(post.Feet.X, post.Feet.Z));
                return Math.Clamp((int)(((wide ? local.X : local.Y) / half + 1) * .5f * rows), 0, rows - 1) == row;
            });
            if (own.Count > 0) posts = own;
        }
        return [.. posts];
    }

    /// <summary>Gives every soldier one of the places.</summary>
    /// <param name="aim">Direction in radians in which the squad aims. Without one the soldiers watch all sides.</param>
    internal static SquadPost[] Choose(SquadPost[] posts, Vector3 squad, float? aim)
    {
        var middle = new Vector2(squad.X, squad.Z);
        Vector2? towards = aim is { } yaw ? new Vector2(MathF.Sin(yaw), MathF.Cos(yaw)) : null;
        var chosen = new SquadPost[SquadSoldiers.Count];
        for (int soldier = 0; soldier < chosen.Length; soldier++)
        {
            float best = float.MaxValue;
            foreach (SquadPost post in posts)
            {
                if (chosen.Any(taken => taken.Number == post.Number)) continue;
                float distance = Vector2.Distance(new(post.Feet.X, post.Feet.Z), middle);
                // Whoever aims needs a window on that side. Whoever only watches takes a side of his own.
                float score = distance + (distance > Farthest ? 100 : 0) + (towards is { } target ? (Vector2.Dot(post.Out, target) > .35f ? 0 : 200)
                    : 25 * chosen.Take(soldier).Count(taken => Vector2.Dot(taken.Out, post.Out) > .9f));
                if (score < best) (best, chosen[soldier]) = (score, post);
            }
            if (chosen[soldier].Number == 0) break;
            // Nobody can lean out so far that he sees along the wall.
            float ahead = MathF.Atan2(chosen[soldier].Out.X, chosen[soldier].Out.Y);
            float turn = aim is { } look ? MathF.IEEERemainder(look - ahead, MathF.Tau) : 0;
            chosen[soldier] = chosen[soldier] with { Look = ahead + (chosen[soldier].IsRoof ? turn : MathF.Abs(turn) > MathF.PI / 2 ? 0 : Math.Clamp(turn, -MostTurn, MostTurn)) };
        }
        return chosen;
    }

    private static void AddRoof(List<SquadPost> posts, (Vector2 From, Vector2 To, float Height) roof, float scale, in SolidBox walls)
    {
        Vector2 from = roof.From * scale + new Vector2(RoofInset), to = roof.To * scale - new Vector2(RoofInset);
        for (int side = 0; side < 4; side++)
        {
            Vector2 ahead = side switch { 0 => new(0, 1), 1 => new(1, 0), 2 => new(0, -1), _ => new(-1, 0) };
            float length = side % 2 == 0 ? to.X - from.X : to.Y - from.Y;
            int count = Math.Clamp((int)(length / SoldierSpacing), 1, 24);
            for (int i = 0; i < count; i++)
            {
                float along = (i + .5f) / count;
                Vector2 place = side switch
                {
                    0 => new(from.X + (to.X - from.X) * along, to.Y),
                    1 => new(to.X, from.Y + (to.Y - from.Y) * along),
                    2 => new(from.X + (to.X - from.X) * along, from.Y),
                    _ => new(from.X, from.Y + (to.Y - from.Y) * along)
                };
                Add(posts, posts.Count + 1, walls, place, ahead, walls.Bottom + roof.Height * scale, isRoof: true);
            }
        }
    }

    private static void Add(List<SquadPost> posts, int number, in SolidBox walls, Vector2 place, Vector2 ahead, float feet, bool isRoof = false)
    {
        if (!isRoof) place -= ahead * Behind;
        Vector2 at = walls.Middle + walls.Across * place.X + walls.Ahead * place.Y;
        posts.Add(new(number, new(at.X, feet, at.Y), walls.Across * ahead.X + walls.Ahead * ahead.Y, 0, isRoof));
    }
}
