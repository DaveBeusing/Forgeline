using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Game;

namespace ForgeLine.Presentation.Squads;

/// <summary>What pushed the soldiers of a squad. A later value counts more when a tick brings several hits.</summary>
internal enum HitForce
{
    None,
    /// <summary>Hit by somebody whom the player does not see. The direction must stay unknown.</summary>
    Unknown,
    /// <summary><see cref="SquadHit.Where"/> is the direction in which the bullet flew.</summary>
    Bullet,
    /// <summary>An explosion whose exact place would give away the shooter. It throws everybody away from the middle of the squad.</summary>
    Around,
    /// <summary><see cref="SquadHit.Where"/> is the place of the explosion.</summary>
    Blast
}

/// <summary>What hit a squad in a tick, as far as the player may know it. All directions are on the ground plan (x, z).</summary>
internal readonly record struct SquadHit(HitForce Force, Vector2 Where = default)
{
    private const float ThrowReach = 9, FallLength = 1.6f, ThrowLength = 2.8f;

    internal static SquadHit Of(in CombatEvent item, in CombatPresentationFacts observed)
    {
        Vector2 place = new(item.Position.X, item.Position.Z);
        // Artillery comes down where it was aimed at, so its explosion says nothing about the gun.
        if (item.Weapon == DirectorateContent.WeaponIds.MobileArtillery || item.Weapon == DirectorateContent.WeaponIds.Mortar || VfxPresentationCatalog.IsThrown(item.Weapon) || GroundAttackText.IsLoad(item.Weapon)) return observed.PositionVisible ? new(HitForce.Blast, place) : new(HitForce.Unknown);
        bool explodes = VfxPresentationCatalog.ResolveImpactExplosion(item.Weapon) is not null;
        if (!observed.SourceVisible) return new(explodes ? HitForce.Around : HitForce.Unknown);
        if (explodes) return new(HitForce.Blast, place);
        Vector2 flight = place - new Vector2(observed.SourceTransform.Position.X, observed.SourceTransform.Position.Z);
        return flight.LengthSquared() > 1e-4f ? new(HitForce.Bullet, Vector2.Normalize(flight)) : new(HitForce.Unknown);
    }

    internal SquadHit Or(SquadHit other) => other.Force > Force ? other : this;

    internal bool IsExplosion => Force is HitForce.Around or HitForce.Blast;

    /// <summary>The direction in which a soldier is pushed, or zero if there is none.</summary>
    internal Vector2 PushAt(Vector2 place, Vector2 middle)
    {
        Vector2 push = Force switch { HitForce.Bullet => Where, HitForce.Blast => place - Where, HitForce.Around => place - middle, _ => Vector2.Zero };
        return push.LengthSquared() > 1e-4f ? Vector2.Normalize(push) : Vector2.Zero;
    }

    /// <summary>How a soldier who stays on his feet reacts.</summary>
    /// <param name="look">The direction in which he looks, in radians.</param>
    internal InfantryAction Stagger(Vector2 place, Vector2 middle, float look)
    {
        Vector2 push = PushAt(place, middle);
        if (push == Vector2.Zero) return InfantryAction.Hit;
        float angle = AngleTo(push, look);
        return MathF.Abs(angle) < MathF.PI / 4 ? InfantryAction.HitAhead : MathF.Abs(angle) > MathF.PI * 3 / 4 ? InfantryAction.Hit :
            angle > 0 ? InfantryAction.HitLeft : InfantryAction.HitRight;
    }

    /// <summary>Lets a soldier fall away from what hit him, onto the ground that is there.</summary>
    /// <param name="yaw">Direction of the squad in radians.</param>
    internal Soldier Fell(in Soldier soldier, Vector3 squad, float yaw, SquadSurroundings? surroundings)
    {
        Vector2 middle = new(squad.X, squad.Z), place = middle + SquadMovement.Turned(soldier.Place, yaw), push = PushAt(place, middle);
        InfantryAction action = InfantryAction.Death; float twist = 0;
        if (push != Vector2.Zero)
        {
            float angle = AngleTo(push, yaw + soldier.Turn);
            // A wall behind him stops the flight.
            if (IsExplosion && (Force == HitForce.Around || Vector2.Distance(place, Where) < ThrowReach) &&
                surroundings?.IsInside(place + push * (ThrowLength * .5f)) != true && surroundings?.IsInside(place + push * ThrowLength) != true)
                (action, twist) = MathF.Abs(angle) <= MathF.PI / 2 ? (InfantryAction.BlownAhead, angle) : (InfantryAction.BlownBack, Wrapped(angle - MathF.PI));
            else (action, twist) = MathF.Abs(angle) <= MathF.PI / 4 ? (InfantryAction.FallAhead, angle) : MathF.Abs(angle) >= MathF.PI * 3 / 4 ? (InfantryAction.FallBack, Wrapped(angle - MathF.PI)) :
                angle > 0 ? (InfantryAction.FallLeft, angle - MathF.PI / 2) : (InfantryAction.FallRight, angle + MathF.PI / 2);
        }
        float look = yaw + soldier.Turn + twist, length = action is InfantryAction.BlownAhead or InfantryAction.BlownBack ? ThrowLength : FallLength;
        Vector2 way = push != Vector2.Zero ? push : new(MathF.Sin(look), MathF.Cos(look));
        Vector2 ground = surroundings?.SlopeAt(place, place + way * length, squad) ?? Vector2.Zero;
        return soldier with
        {
            Pose = new(true, action, 0, false), Velocity = Vector2.Zero, Twist = twist, Ground = SquadMovement.Turned(ground, -yaw)
        };
    }

    private static float AngleTo(Vector2 direction, float look) => Wrapped(MathF.Atan2(direction.X, direction.Y) - look);
    private static float Wrapped(float angle) => MathF.IEEERemainder(angle, MathF.Tau);
}
