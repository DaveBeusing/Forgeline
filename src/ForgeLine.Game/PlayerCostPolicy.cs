using ForgeLine.Core;

namespace ForgeLine.Game;

/// <summary>
/// Which costs a match charges to its human players. Every match starts with normal costs; only the developer
/// tools can change them. Computer opponents always pay, so a test match keeps a normal opponent.
/// </summary>
public sealed class PlayerCostPolicy
{
    private readonly HashSet<PlayerId> _humanPlayers;

    public PlayerCostPolicy(IEnumerable<PlayerId> humanPlayers)
    {
        ArgumentNullException.ThrowIfNull(humanPlayers);
        _humanPlayers = [.. humanPlayers];
    }

    /// <summary>A policy that never changes anything, for systems that run without a match.</summary>
    internal static PlayerCostPolicy Normal { get; } = new([]);

    public bool FreeMaterials { get; private set; }

    public bool FreeSupply { get; private set; }

    public bool InstantWork { get; private set; }

    /// <summary>Buildings, conveyors, units, research and repairs need no materials.</summary>
    public bool WaivesMaterials(PlayerId player) => FreeMaterials && _humanPlayers.Contains(player);

    /// <summary>Fuel, ammunition and smoke charges of units stay full.</summary>
    public bool WaivesSupply(PlayerId player) => FreeSupply && _humanPlayers.Contains(player);

    /// <summary>Started construction, unit production and research finish on the next tick.</summary>
    public bool FinishesInstantly(PlayerId player) => InstantWork && _humanPlayers.Contains(player);

    internal void Set(bool freeMaterials, bool freeSupply, bool instantWork)
    {
        FreeMaterials = freeMaterials;
        FreeSupply = freeSupply;
        InstantWork = instantWork;
    }
}
