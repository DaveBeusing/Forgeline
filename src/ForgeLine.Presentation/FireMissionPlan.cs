using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>What the player is about to order from the selected artillery.</summary>
/// <param name="ScatterMeters">How far the rounds can miss the place.</param>
/// <param name="DangerMeters">Up to here a round can hurt somebody. 0 for smoke.</param>
/// <param name="FlightSeconds">The longest flight of the guns that reach the place.</param>
/// <param name="OwnInDanger">Own units and buildings that a round can hurt, at the moment.</param>
public readonly record struct FireMissionPlan(Vector3 Target, bool Smoke, int Guns, int GunsInRange, bool TooClose, int Rounds, float ScatterMeters, float DangerMeters,
    float FlightSeconds, int OwnInDanger)
{
    /// <summary>Counts the guns that reach the place. Without any, all of them are asked, so that the warning never depends on it.</summary>
    public static FireMissionPlan? Create(PresentationSnapshot? snapshot, Vector3 target, int roundsPerGun, bool smoke)
    {
        if (snapshot?.PlayerActions?.Tactical is not { Artillery.Count: > 0 } tactical) return null;
        bool seen = FireMissionOverlay.Sees(snapshot.Intelligence, target);
        int guns = 0, reach = 0;
        bool close = false;
        float scatter = 0, danger = 0, flight = 0;
        for (int pass = 0; pass < 2 && reach == 0; pass++)
            foreach (PlayerArtilleryActionReadModel gun in tactical.Artillery)
            {
                if (smoke && gun.SmokeRadiusMeters <= 0) continue;
                if (pass == 0) guns++;
                float distance = Vector2.Distance(new(gun.Position.X, gun.Position.Z), new(target.X, target.Z));
                bool reaches = distance >= gun.MinimumRangeMeters && distance <= gun.MaximumRangeMeters;
                close |= distance < gun.MinimumRangeMeters;
                if (pass == 0 && !reaches) continue;
                if (reaches) reach++;
                float miss = seen ? gun.ObservedScatterMeters : gun.ScatterMeters;
                scatter = MathF.Max(scatter, miss);
                // The sight on the place can get lost before the rounds are fired, so the danger counts the larger spread.
                danger = MathF.Max(danger, MathF.Max(gun.ScatterMeters, gun.ObservedScatterMeters) + gun.AreaRadiusMeters);
                if (gun.ProjectileSpeedMetersPerSecond > 0) flight = MathF.Max(flight, distance / gun.ProjectileSpeedMetersPerSecond);
            }
        if (guns == 0) return null;
        int own = 0;
        if (smoke) danger = 0;
        else foreach (Vector2 place in snapshot.Aim?.OwnPlaces ?? []) if (Vector2.Distance(place, new(target.X, target.Z)) <= danger) own++;
        return new(target, smoke, guns, reach, reach == 0 && close, reach * roundsPerGun, scatter, danger, flight, own);
    }
}

/// <summary>Names the squares of the map, the same ones everywhere: letters from west to east, numbers from the top of the map.</summary>
public static class MapGrid
{
    public const int MaximumColumns = 26;

    /// <summary>100 m, or as many times twice of it as it takes for the letters to suffice.</summary>
    public static float SquareMeters(in AxisAlignedBounds world)
    {
        float size = 100, longest = MathF.Max(world.Maximum.X - world.Minimum.X, world.Maximum.Z - world.Minimum.Z);
        while (float.IsFinite(longest) && longest > size * MaximumColumns) size *= 2;
        return size;
    }

    /// <summary>Writes the name of the square, or nothing outside the map.</summary>
    public static int Square(Span<char> text, in AxisAlignedBounds world, Vector3 place)
    {
        float size = SquareMeters(world), x = place.X - world.Minimum.X, z = place.Z - world.Minimum.Z;
        if (!(x >= 0) || !(z >= 0) || place.X > world.Maximum.X || place.Z > world.Maximum.Z) return 0;
        // The far edge still belongs to the last square.
        var (columns, rows) = Count(world);
        return ReadoutFormat.GridSquare(text, Math.Min((int)(x / size), columns - 1), Math.Min((int)(z / size), rows - 1));
    }

    internal static string Name(in AxisAlignedBounds world, Vector3 place)
    {
        Span<char> text = stackalloc char[8];
        return text[..Square(text, world, place)].ToString();
    }

    /// <summary>The point of a place on a drawn map. North is at the top and lies towards smaller Z, so the map is not mirrored against the view.</summary>
    internal static Vector2 OnMap(Vector3 place, in HudRect map, in AxisAlignedBounds world)
    {
        Vector2 share = RtsMinimapModelBuilder.NormalizeWorldPosition(place, world);
        return new(map.X + share.X * map.Width, map.Y + share.Y * map.Height);
    }

    /// <summary>The place under a point of a drawn map, without a height.</summary>
    internal static Vector3 Place(Vector2 point, in HudRect map, in AxisAlignedBounds world) =>
        new(world.Minimum.X + (point.X - map.X) / map.Width * (world.Maximum.X - world.Minimum.X), 0,
            world.Minimum.Z + (point.Y - map.Y) / map.Height * (world.Maximum.Z - world.Minimum.Z));

    /// <summary>The squares from west to east and from north to south.</summary>
    public static (int Columns, int Rows) Count(in AxisAlignedBounds world)
    {
        float size = SquareMeters(world);
        return (Math.Max(1, (int)MathF.Ceiling((world.Maximum.X - world.Minimum.X) / size)), Math.Max(1, (int)MathF.Ceiling((world.Maximum.Z - world.Minimum.Z) / size)));
    }
}
