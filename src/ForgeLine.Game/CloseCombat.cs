using ForgeLine.Combat;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>A squad that fights inside a building.</summary>
/// <param name="Attacks">It came in to clear the building.</param>
/// <param name="Side">The door through which it came in and runs away, see <see cref="Stronghold.DoorOf"/>.</param>
/// <param name="Readiness">Share of its strength that it can use. Suppression from before the fight lowers it.</param>
/// <param name="StartedAtTick">When the first squad came in. All squads of a fight share it.</param>
public readonly record struct CloseCombat(bool Attacks, int Side, double Readiness, SimulationTick StartedAtTick);

/// <summary>One squad in the rules of a fight inside a building.</summary>
/// <param name="Skill">Share of the strength of a rifle squad with the same health.</param>
public record struct CloseCombatant(double Health, double Maximum, double Skill, double Readiness)
{
    /// <summary>Health that its grenades cost the defenders in total when it comes in.</summary>
    public double Grenades { get; init; } = CloseCombatRules.GrenadeDamage;
    public readonly bool Fights => Health > Maximum * CloseCombatRules.BreakingPoint;
    internal readonly double Power => Fights ? Health * Skill * Readiness : 0;
}

/// <summary>
/// The rules of a fight inside a building. The match and the estimate for the player use the same ones.
/// Every second each side takes damage that depends on the strength of the other one and on luck. A squad that has lost three
/// quarters of its health gives up. Nobody holds out longer than <see cref="Rounds"/> seconds.
/// </summary>
public static class CloseCombatRules
{
    public const int Rounds = 22;
    /// <summary>Seconds at the door before a squad goes in. Until then the order can be cancelled.</summary>
    public const int BreachSeconds = 2;
    /// <summary>Below this share of its full health a squad gives up.</summary>
    public const double BreakingPoint = .25;
    /// <summary>Health that the grenades of each attacking squad cost the defenders in total, unless it carries more of them.</summary>
    public const double GrenadeDamage = 10;
    private const double DamagePerSecond = .06, DefenderBonus = 1.3, EngineerSkill = .7;
    // A side lands a burst in one of so many seconds. That gives the smaller side a chance.
    private const int SecondsPerBurst = 4;

    public static double SkillOf(UnitRole roles) => roles.Has(UnitRole.Engineer) ? EngineerSkill : 1;

    /// <summary>Pinned defenders are worth about as much to the attackers as a second squad.</summary>
    public static double ReadinessOf(SuppressionLevel suppression) => suppression switch
    {
        SuppressionLevel.Pinned => .35, SuppressionLevel.Suppressed => .6, _ => 1
    };

    /// <summary>Damage that every squad of a side takes in one second.</summary>
    /// <param name="enemy">Sum of the powers of the other side.</param>
    internal static double DamageOf(double enemy, bool enemyDefends, int squads, SimulationRandom random)
    {
        bool burst = random.NextUInt32() % SecondsPerBurst == 0;
        return squads == 0 || !burst ? 0 : enemy * (enemyDefends ? DefenderBonus : 1) * DamagePerSecond * SecondsPerBurst / squads;
    }

    /// <summary>One second of a fight.</summary>
    /// <returns>Damage for every fighting attacker and for every fighting defender.</returns>
    internal static (double Attackers, double Defenders) Fight(ReadOnlySpan<CloseCombatant> attackers, ReadOnlySpan<CloseCombatant> defenders, SimulationRandom random)
    {
        (double attack, int attacking) = Sum(attackers);
        (double defence, int defending) = Sum(defenders);
        return (DamageOf(defence, true, attacking, random), DamageOf(attack, false, defending, random));
    }

    private static (double Power, int Squads) Sum(ReadOnlySpan<CloseCombatant> side)
    {
        double power = 0; int squads = 0;
        foreach (CloseCombatant squad in side) if (squad.Fights) { power += squad.Power; squads++; }
        return (power, squads);
    }

    /// <summary>When time is up, the side with less power left gives up. Equal sides leave the building to the defenders.</summary>
    internal static bool AttackersAreStronger(ReadOnlySpan<CloseCombatant> attackers, ReadOnlySpan<CloseCombatant> defenders) =>
        Sum(attackers).Power > Sum(defenders).Power * DefenderBonus;

    /// <summary>Plays an assault to its end and returns whether the attackers win.</summary>
    /// <param name="attackers">All squads of the assault in the order in which they go in.</param>
    /// <param name="room">Squads that fit into the building. The other attackers follow when one of the first gives up.</param>
    public static bool Play(Span<CloseCombatant> attackers, Span<CloseCombatant> defenders, int room, SimulationRandom random)
    {
        ArgumentNullException.ThrowIfNull(random);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(room);
        int inside = 0;
        for (int second = 1; ; second++)
        {
            // Squads that gave up go to the end.
            int able = 0, stayed = 0;
            for (int i = 0; i < attackers.Length; i++)
                if (attackers[i].Fights)
                {
                    if (i < inside) stayed++;
                    (attackers[able], attackers[i]) = (attackers[i], attackers[able]);
                    able++;
                }
            int defending = Sum(defenders).Squads;
            if (able == 0 || defending == 0) return able > 0;
            // A new fight begins when the first squads have lost before the next ones were in.
            if (stayed == 0) second = 1;
            inside = Math.Min(room, able);
            Span<CloseCombatant> fighting = attackers[..inside];
            double grenades = 0;
            foreach (ref readonly CloseCombatant squad in fighting[stayed..]) grenades += squad.Grenades;
            Hurt(defenders, grenades / defending);
            if (second > Rounds)
            {
                if (AttackersAreStronger(fighting, defenders)) return true;
                foreach (ref CloseCombatant squad in fighting) squad.Health = 0;
                continue;
            }
            (double toAttackers, double toDefenders) = Fight(fighting, defenders, random);
            Hurt(fighting, toAttackers); Hurt(defenders, toDefenders);
        }
    }

    private static void Hurt(Span<CloseCombatant> side, double damage)
    {
        foreach (ref CloseCombatant squad in side) if (squad.Fights) squad.Health -= damage;
    }

    /// <summary>
    /// The share of fights that the attackers win. It plays the same 200 fights every time, so the same squads always get the
    /// same answer and the random numbers of the match stay untouched.
    /// </summary>
    public static double Estimate(ReadOnlySpan<CloseCombatant> attackers, ReadOnlySpan<CloseCombatant> defenders, int room)
    {
        const int fights = 200;
        if (attackers.IsEmpty) return 0;
        Span<CloseCombatant> ours = stackalloc CloseCombatant[attackers.Length], theirs = stackalloc CloseCombatant[defenders.Length];
        var random = new SimulationRandom(0x5EED);
        int won = 0;
        for (int i = 0; i < fights; i++)
        {
            attackers.CopyTo(ours); defenders.CopyTo(theirs);
            if (Play(ours, theirs, room, random)) won++;
        }
        return won / (double)fights;
    }
}
