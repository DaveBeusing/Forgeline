using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using ForgeLine.Combat;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

[JsonConverter(typeof(JsonStringEnumConverter<OpponentCommanderId>))]
public enum OpponentCommanderId : byte { None = 0, Hammer = 1, Fox = 2, Wall = 3, Foreman = 4 }

/// <summary>What a commander does differently. The default changes nothing.</summary>
public sealed record SkirmishCommanderPolicy
{
    public OpponentCommanderId Id { get; init; }

    /// <summary>Units on top of the usual full force.</summary>
    public int ExtraTanks { get; init; }
    public int ExtraInfantry { get; init; }
    public int ExtraArtillery { get; init; }
    public int ExtraSupportTeams { get; init; }

    /// <summary>Fit units that gather near the base before an attack leaves. Zero keeps the usual number.</summary>
    public int GatheredUnits { get; init; }

    /// <summary>Until this many units are gathered, the first attack waits as well. The patience of the opponent still ends the wait.</summary>
    public bool OpeningWaits { get; init; }

    /// <summary>Units of the supporting group that attacks from another direction. Zero means one direction only.</summary>
    public int SupportingUnits { get; init; }

    /// <summary>Steel that has to be left over before field defences are built.</summary>
    public double DefenceSteel { get; init; } = 300;

    /// <summary>Field defences come before the full force.</summary>
    public bool DefendsEarly { get; init; }

    /// <summary>Tasks that this commander likes. They come first, get one unit more and do not wait for the second gun.</summary>
    public UnitRole Favours { get; init; }

    public void Validate()
    {
        if (!Enum.IsDefined(Id)) throw new ArgumentOutOfRangeException(nameof(Id));
        Range(ExtraTanks, 0, 8, nameof(ExtraTanks));
        Range(ExtraInfantry, 0, 12, nameof(ExtraInfantry));
        Range(ExtraArtillery, 0, 4, nameof(ExtraArtillery));
        Range(ExtraSupportTeams, 0, 4, nameof(ExtraSupportTeams));
        Range(GatheredUnits, 0, 24, nameof(GatheredUnits));
        Range(SupportingUnits, 0, 8, nameof(SupportingUnits));
        if (!double.IsFinite(DefenceSteel) || DefenceSteel < 0) throw new ArgumentOutOfRangeException(nameof(DefenceSteel));

        static void Range(int value, int minimum, int maximum, string name)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, minimum, name);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, maximum, name);
        }
    }
}

public sealed record OpponentCommanderProfile(OpponentCommanderId Id, string Key, string DisplayName, SkirmishCommanderPolicy Policy);

/// <summary>The commanders. Each one is a validated profile on top of the difficulty, not separate code.</summary>
public static class OpponentCommanders
{
    private static readonly OpponentCommanderProfile[] Profiles =
    [
        new(OpponentCommanderId.Hammer, "commander.hammer.v1", "Hammer", new()
            { Id = OpponentCommanderId.Hammer, ExtraTanks = 3, GatheredUnits = 12, OpeningWaits = true, SupportingUnits = 3, Favours = UnitRole.Breacher }),
        new(OpponentCommanderId.Fox, "commander.fox.v1", "Fox", new()
            { Id = OpponentCommanderId.Fox, ExtraInfantry = 2, SupportingUnits = 5, Favours = UnitRole.Raider | UnitRole.Observer }),
        new(OpponentCommanderId.Wall, "commander.wall.v1", "Wall", new()
            { Id = OpponentCommanderId.Wall, ExtraArtillery = 1, ExtraSupportTeams = 1, GatheredUnits = 10, SupportingUnits = 2, DefenceSteel = 120, DefendsEarly = true, Favours = UnitRole.TankHunter | UnitRole.Marksman }),
        new(OpponentCommanderId.Foreman, "commander.foreman.v1", "Foreman", new()
            { Id = OpponentCommanderId.Foreman, ExtraTanks = 2, ExtraInfantry = 2, ExtraArtillery = 1, GatheredUnits = 14, OpeningWaits = true, SupportingUnits = 4, Favours = UnitRole.TroopTruck | UnitRole.CloseAssault })
    ];

    public static IReadOnlyList<OpponentCommanderProfile> All { get; } = Array.AsReadOnly(Profiles);

    static OpponentCommanders()
    {
        foreach (var profile in Profiles)
        {
            profile.Policy.Validate();
            foreach (var difficulty in OpponentDifficultyProfiles.All) Lead(difficulty.Configuration, profile.Id).Validate();
        }
    }

    public static OpponentCommanderProfile Get(OpponentCommanderId id) =>
        Profiles.FirstOrDefault(p => p.Id == id) ?? throw new ArgumentOutOfRangeException(nameof(id));

    /// <summary>The same seed always sends the same commander.</summary>
    public static OpponentCommanderId Draw(ulong seed)
    {
        // Neighbouring seeds must not send the commanders in turn.
        ulong mixed = (seed ^ seed >> 30) * 0xBF58476D1CE4E5B9UL;
        mixed = (mixed ^ mixed >> 27) * 0x94D049BB133111EBUL;
        return Profiles[(int)((mixed ^ mixed >> 31) % (ulong)Profiles.Length)].Id;
    }

    /// <summary>Puts a commander on top of a difficulty. None gives back the plain difficulty.</summary>
    public static SkirmishOpponentConfiguration Lead(SkirmishOpponentConfiguration difficulty, OpponentCommanderId id)
    {
        ArgumentNullException.ThrowIfNull(difficulty);
        if (id == OpponentCommanderId.None) return difficulty with { Commander = new() };
        SkirmishRaidConfiguration raids = difficulty.Raids;
        return id switch
        {
            OpponentCommanderId.Hammer => difficulty with
            {
                Commander = Get(id).Policy, MaximumAttackUnits = difficulty.MaximumAttackUnits + 4,
                Raids = raids with { CooldownTicks = raids.CooldownTicks * 4 }
            },
            OpponentCommanderId.Fox => difficulty with
            {
                Commander = Get(id).Policy,
                Raids = raids with { MaximumUnits = 3, CooldownTicks = Math.Max(200, raids.CooldownTicks / 2), SearchTicks = Math.Max(20, raids.SearchTicks / 2), MaximumDistanceMeters = 1_600 }
            },
            OpponentCommanderId.Wall => difficulty with
            {
                Commander = Get(id).Policy, DefensiveRadiusMeters = difficulty.DefensiveRadiusMeters + 100,
                Raids = raids with { CooldownTicks = raids.CooldownTicks * 4 }
            },
            _ => difficulty with
            {
                Commander = Get(id).Policy, ExpansionReadinessThreshold = Math.Max(.35, difficulty.ExpansionReadinessThreshold - .15),
                MinimumCargoTrucks = difficulty.MinimumCargoTrucks + 1, MaximumAttackUnits = difficulty.MaximumAttackUnits + 4,
                Raids = raids with { Enabled = false }
            }
        };
    }

    public static MatchScenarioSettings Apply(MatchScenarioSettings settings, IReadOnlyDictionary<ulong, OpponentCommanderId> assignments)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(assignments);
        var configurations = settings.OpponentConfigurations.ToDictionary(p => p.Key, p => p.Value);
        foreach (var (player, commander) in assignments.OrderBy(p => p.Key))
        {
            if (!configurations.TryGetValue(player, out var difficulty))
                throw new ArgumentException("A commander must be assigned to a configured participant.", nameof(assignments));
            configurations[player] = Lead(difficulty, commander);
        }
        var result = settings with { OpponentConfigurations = new ReadOnlyDictionary<ulong, SkirmishOpponentConfiguration>(configurations) };
        result.Validate();
        return result;
    }
}
