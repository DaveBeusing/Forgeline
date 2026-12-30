using ForgeLine.Core;

namespace ForgeLine.Game;

public readonly record struct BuildingWreckPresentationIdentity(
    BuildingId BuildingId,
    PlayerId Owner)
{
    /// <summary>When the building was lost. Zero if nobody knows, as for ruins that belong to a map.</summary>
    public ulong DestroyedTick { get; init; }
}
