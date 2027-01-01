using System.Text.Json.Serialization;
using ForgeLine.Core;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>What a computer opponent may use besides plain attacks. Every tool has its own decision and can be switched off.</summary>
[Flags]
public enum OpponentTools
{
    None = 0,
    /// <summary>Machine gun and anti-tank teams set up behind the line.</summary>
    SupportTeams = 1 << 0,
    /// <summary>Squads in a fight take over houses, bunkers and own buildings nearby.</summary>
    HoldHouses = 1 << 1,
    /// <summary>Squads storm a house with an identified enemy inside.</summary>
    AssaultHouses = 1 << 2,
    /// <summary>Machine guns keep a known place under fire when nobody can be aimed at there.</summary>
    SuppressiveFire = 1 << 3,
    /// <summary>Mortars follow the line and fire at contacts.</summary>
    Mortars = 1 << 4,
    /// <summary>Smoke between an enemy and squads that he pins down in the open.</summary>
    Smoke = 1 << 5,
    /// <summary>Trenches, wire, a weapon position and a bunker on the threatened side of the base.</summary>
    FieldDefences = 1 << 6,
    /// <summary>Fighting vehicles bring the squads forward.</summary>
    Transports = 1 << 7,
    /// <summary>Medics and replacements for decimated squads.</summary>
    Care = 1 << 8,
    /// <summary>Experienced units leave the fight earlier.</summary>
    SaveVeterans = 1 << 9,
    /// <summary>Vehicles drive at identified artillery that threatens the base.</summary>
    HuntGuns = 1 << 10,
    /// <summary>Recon and marksman teams, assault squads, raiders, missile carriers, troop trucks and assault tanks for tasks that need them.</summary>
    SpecialUnits = 1 << 11,
    /// <summary>Units and positions against aircraft that have been seen or heard.</summary>
    AirDefence = 1 << 12,
    /// <summary>A small air defence from the time on at which aircraft are possible.</summary>
    EarlyAirDefence = 1 << 13,
    /// <summary>Teams with attack drones against single vehicles and guns.</summary>
    Drones = 1 << 14,
    /// <summary>Transport helicopters bring squads behind the front and loads to units without a depot nearby.</summary>
    AirLift = 1 << 15,
    /// <summary>Gunships, ground-attack aircraft and fighters.</summary>
    AirAttacks = 1 << 16,
    All = (1 << 17) - 1
}

/// <summary>Why a tool was used. It never names an enemy unit or its place.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OpponentToolReason>))]
public enum OpponentToolReason : byte
{
    None, BehindTheLine, InFrontOfTheBase, EnemyNearby, EnemyInside, UnidentifiedContact, OutOfSight, IdentifiedEnemy,
    PinnedInTheOpen, ThreatenedSide, LongWay, DecimatedSquad, DamagedVeteran, UnitForATask, GuardThePlace, Located,
    Breakthrough, LocatedLauncher, KnownStrongpoint, KnownIndustry, EnemyBridgehead, KnownAircraft, BehindTheFront, CutOff, WatchTheFront, TooManyLosses
}

/// <summary>How often an opponent has used a tool since the start or the last load, and the reason of the last time.</summary>
public readonly record struct OpponentToolUse(
    ulong Player, [property: JsonConverter(typeof(JsonStringEnumConverter<OpponentTools>))] OpponentTools Tool,
    OpponentToolReason Reason, int Uses, ulong LastTick);

public sealed partial class SkirmishOpponentSystem
{
    // Only for reports. No decision reads it, so it is not part of a save.
    private readonly SortedDictionary<(ulong Player, OpponentTools Tool), OpponentToolUse> _toolUses = [];

    public IReadOnlyList<OpponentToolUse> CaptureToolUses() => [.. _toolUses.Values];

    private void Record(SimulationContext context, PlayerId player, OpponentTools tool, OpponentToolReason reason)
    {
        var key = (player.Value, tool);
        _toolUses[key] = new(player.Value, tool, reason, _toolUses.GetValueOrDefault(key).Uses + 1, context.Tick.Value);
    }
}
