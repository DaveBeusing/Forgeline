using ForgeLine.Simulation;

namespace ForgeLine.Game;

public sealed partial class SkirmishOpponentSystem
{
    // An opponent whose economy has collapsed may never get another tank or a full supply truck.
    // After a long wait it attacks with the units that are still ready. Otherwise the match would never end.
    private static bool IsDueForLastPush(SimulationContext context, in SkirmishOpponentState state, SkirmishOpponentConfiguration configuration) =>
        state.DeepOffensiveCommitted &&
        (state.LastPush || context.Tick.Value >= state.LastOffensiveTick.Value + configuration.OffensivePatienceTicks);
}
