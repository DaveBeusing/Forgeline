using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Game;

namespace ForgeLine.Presentation.Squads;

/// <summary>Where one soldier of a squad is and what he does.</summary>
/// <param name="Place">Metres to the left (X) and ahead (Y) of the squad.</param>
/// <param name="Turn">Radians by which he looks further to the left than the squad.</param>
/// <param name="Rise">Metres that his ground is higher than the squad.</param>
/// <param name="Pose">What he does. Every soldier walks for himself.</param>
/// <param name="Velocity">Metres per second to his left (X) and ahead of him (Y).</param>
internal readonly record struct Soldier(bool IsPresent, Vector2 Place, float Turn, float Rise, InfantryAnimationPose Pose, Vector2 Velocity)
{
    /// <summary>Radians by which he turns further to the left while he falls.</summary>
    internal float Twist { get; init; }
    /// <summary>Rise per metre to the left (X) and ahead (Y) of the squad of the ground on which a fallen soldier lies.</summary>
    internal Vector2 Ground { get; init; }
    /// <summary>Metres that a fallen soldier has disappeared into the ground.</summary>
    internal float Sunk { get; init; }
    /// <summary>Seconds for which he still keeps the place from which he fought.</summary>
    internal float Alert { get; init; }
    /// <summary>His window or place on a roof, see <see cref="SquadPost.Number"/>. 0 in the open.</summary>
    internal int Post { get; init; }
}

/// <summary>
/// The soldiers of one squad after a completed tick. This is only a picture that follows from the squad, its surroundings
/// and its identity. The simulation knows a squad as a single unit and none of this is saved.
/// </summary>
internal sealed class SquadSoldiers(Soldier[] soldiers) : IEquatable<SquadSoldiers>
{
    /// <summary>The most soldiers in a squad.</summary>
    internal const int Count = 4;
    /// <summary>
    /// The soldiers of a crew that carries one heavy weapon together, or 0 for any other squad. The first one serves the
    /// weapon.
    /// </summary>
    internal static int CrewOf(UnitId unit) => UnitRoles.IsInfantry(unit) && !UnitRoles.Of(unit).Has(UnitRole.LineInfantry | UnitRole.Engineer) ? UnitRoles.SoldiersOf(unit) : 0;
    /// <summary>No soldier goes farther from the middle of his squad.</summary>
    internal const float MostDistance = 4;
    /// <summary>Metres to the left and ahead at which the figures stand in the mesh. PLACES in infantry_poses.py has the same.</summary>
    internal static readonly Vector2[] MeshPlaces = [new(.09f, .40f), new(-.72f, .25f), new(.72f, -.25f), new(-.34f, -.72f)];

    internal ReadOnlySpan<Soldier> All => soldiers;
    internal Soldier this[int index] => soldiers[index];
    /// <summary>Metres from the middle of the squad to the farthest soldier in a building or on a rope. 0 in the open.</summary>
    internal float Reach { get; init; }
    /// <summary>Somebody still slides down a rope.</summary>
    internal bool OnRopes { get; init; }

    public bool Equals(SquadSoldiers? other) => ReferenceEquals(this, other) || other is not null && All.SequenceEqual(other.All);
    public override bool Equals(object? obj) => Equals(obj as SquadSoldiers);
    public override int GetHashCode() => HashCode.Combine(soldiers[0].Place, soldiers[1].Place, soldiers[2].Place, soldiers[3].Place);

    /// <summary>Soldiers who can still be seen standing. One is left as long as the squad lives.</summary>
    internal static int Strength(double health, double maximum, int count = Count) =>
        !(maximum > 0) || !(health > 0) ? 0 : Math.Clamp((int)Math.Ceiling(health / maximum * count - 1e-9), 1, count);

    /// <summary>The places that a crew leaves empty. These seeds put them last in the order of <see cref="Stands"/>.</summary>
    internal static uint CrewSeed(uint seed, int crew) => unchecked(seed - seed % 6 + (crew == 2 || (seed >> 4 & 1) == 0 ? 0u : 4u));

    /// <summary>
    /// Whether a soldier is among the first <paramref name="strength"/>. The leader is the last to fall, because the squad
    /// speaks and shoots through him. The others follow in an order of their own for every squad.
    /// </summary>
    internal static bool Stands(int soldier, int strength, uint seed)
    {
        if (soldier == 0) return strength > 0;
        int first = (int)(seed % 3), second = (int)(seed / 3 % 2);
        int rank = (soldier - 1 - first + 3) % 3;
        if (rank > 0 && second == 1) rank = 3 - rank;
        return rank + 1 < strength;
    }

    /// <summary>Where the feet of a soldier are in the world, for squads whose instance is in the middle of the ground plan.</summary>
    internal static bool TryLocate(in RenderInstance squad, int soldier, out Vector3 feet)
    {
        Soldier found = squad.MechanicalPose.Infantry.SoldierAt(soldier);
        feet = squad.Transform.Position + Vector3.Transform(new Vector3(found.Place.X, 0, found.Place.Y), squad.Transform.Rotation);
        feet.Y += found.Rise - squad.Transform.Scale.Y * .5f;
        return found.IsPresent;
    }

    internal static Soldier Interpolate(in Soldier before, in Soldier now, float alpha) => !before.IsPresent || !now.IsPresent || before.Post != now.Post ? now : now with
    {
        Place = Vector2.Lerp(before.Place, now.Place, alpha),
        Turn = before.Turn + MathF.IEEERemainder(now.Turn - before.Turn, MathF.Tau) * alpha,
        Rise = before.Rise + (now.Rise - before.Rise) * alpha,
        Sunk = before.Sunk + (now.Sunk - before.Sunk) * alpha,
        Pose = InfantryAnimationPose.Interpolate(before.Pose, now.Pose, alpha)
    };
}
