using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    // An opponent whose economy has collapsed may never get another tank or a full supply truck.
    // After a long wait it attacks with the units that are still ready. Otherwise the match would never end.
    private static bool IsDueForLastPush(SimulationContext context, in SkirmishOpponentState state, SkirmishOpponentConfiguration configuration) =>
        state.LastPush || context.Tick.Value >= state.LastOffensiveTick.Value +
            (state.DeepOffensiveCommitted ? 1UL : FirstOffensivePatience) * configuration.OffensivePatienceTicks;

    /// <summary>The first attack decides the match more than any later one, so it waits longer for a full supply truck.</summary>
    private const ulong FirstOffensivePatience = 3;

    // Before the first attack the wait only counts once the squads and a tank stand ready.
    private static bool CouldAttackWithoutSupplies(OwnedState owned, SkirmishOpponentConfiguration configuration) =>
        owned.CombatUnits.Count >= configuration.MinimumAttackUnits &&
        GetUnitCount(owned, UnitIds.MainBattleTank) >= configuration.MinimumObjectivePressureUnits;
}
