using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>Who controls the airspace over a sector, as far as the own side knows.</summary>
public enum AirspaceState : byte
{
    /// <summary>Nothing is known that could stop an aircraft.</summary>
    Open,
    Own,
    Contested,
    Enemy
}

/// <summary>
/// Counts what can stop aircraft over a sector: air defence in its reach and fighters in the air. The own side comes from its own units,
/// the enemy only from identified contacts of the own reconnaissance.
/// </summary>
public static class AirspaceRules
{
    /// <summary>One side controls a sector when it has this many times as much there. It keeps it until the other side has as much.</summary>
    public const float ControlRatio = 1.5f;

    /// <summary>A fighter moves fast, so a contact counts for this long after it was last seen.</summary>
    public const int RememberFighterSeconds = 10;

    private static readonly WeaponCatalog Weapons = DirectorateContent.CreateWeaponCatalog();
    private static readonly UnitDefinitionCatalog Units = DirectorateContent.CreateUnitCatalog();
    private static readonly float PositionReach = Weapons.GetRequired(DirectorateContent.WeaponIds.PositionFlak).RangeMeters;

    public static AirspaceState Classify(int own, int enemy, AirspaceState current)
    {
        if (own == 0 && enemy == 0) return AirspaceState.Open;
        if (enemy == 0 || own > enemy * (current == AirspaceState.Own ? 1 : ControlRatio)) return AirspaceState.Own;
        return own == 0 || enemy > own * (current == AirspaceState.Enemy ? 1 : ControlRatio) ? AirspaceState.Enemy : AirspaceState.Contested;
    }

    public static string Label(AirspaceState state) => state switch
    {
        AirspaceState.Own => "OUR AIRSPACE", AirspaceState.Contested => "AIRSPACE CONTESTED", AirspaceState.Enemy => "ENEMY AIRSPACE", _ => ""
    };

    public static Vector4 Color(AirspaceState state) => SectorControlRules.Color(state switch
    {
        AirspaceState.Own => SectorState.Secure, AirspaceState.Contested => SectorState.Contested, AirspaceState.Enemy => SectorState.Lost, _ => SectorState.Unknown
    });

    /// <summary>How far an own unit reaches into the air, or zero. A fighter counts for the area that it patrols.</summary>
    internal static float ReachOf(EntityRegistry entities, EntityId unit, ref Vector2 place)
    {
        if (entities.TryGetComponent(unit, out AirMovementState air))
        {
            if (!air.IsAirborne || !entities.HasComponent<AirFighter>(unit)) return 0;
            if (entities.TryGetComponent(unit, out FlightMember member) && entities.IsAlive(member.Flight) && entities.GetComponent<AirFlight>(member.Flight) is { Kind: FlightOrderKind.Patrol, IsScheduled: true } flight)
                place = new(flight.Place.X, flight.Place.Z);
            return AirCombatSystem.PatrolMeters;
        }

        return entities.TryGetComponent(unit, out WeaponState weapon) ? Reach(weapon.WeaponId) : 0;
    }

    /// <summary>How far an identified enemy reaches into the air, or zero.</summary>
    internal static float ReachOf(in IntelligenceContact contact, ulong ageTicks, ulong rate)
    {
        if (!contact.IsIdentified) return 0;
        if (contact.IdentityKey == BattlefieldContactIdentity.AirDefencePosition) return PositionReach;
        if (BattlefieldContactIdentity.IsBuilding(contact.IdentityKey) || !Units.TryGet(new(contact.IdentityKey), out UnitDefinition? unit)) return 0;
        if (unit!.Fighter is not null) return ageTicks <= RememberFighterSeconds * rate ? AirCombatSystem.PatrolMeters : 0;
        return Reach(unit.WeaponId);
    }

    private static float Reach(WeaponId weapon) => Weapons.TryGet(weapon, out WeaponDefinition? gun) && (gun!.Effectiveness.ValidTargets & TargetClassMask.Air) == TargetClassMask.Air ? gun!.RangeMeters : 0;
}
