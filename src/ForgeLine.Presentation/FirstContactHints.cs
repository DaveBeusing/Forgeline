using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>
/// Explains a kind of enemy unit when the player sees it for the first time in a match. It reads only the contacts of the player's own side,
/// so it never tells more than the map does.
/// </summary>
internal sealed class FirstContactHints
{
    /// <summary>A hint that nobody closes makes room for the guide again.</summary>
    internal const int ShownSeconds = 40;

    private static readonly UnitDefinitionCatalog Units = DirectorateContent.CreateUnitCatalog();

    private readonly bool[] _met = new bool[UnitGroups.Count];
    private readonly Queue<UnitGroup> _waiting = new();
    private ulong _since;

    internal UnitGroup? Current { get; private set; }

    internal void Reset()
    {
        Array.Clear(_met);
        _waiting.Clear();
        Current = null;
    }

    /// <summary>Kinds that were met while hints are off count as known.</summary>
    internal void Observe(PresentationSnapshot snapshot, bool enabled)
    {
        if (snapshot.Intelligence is { } intelligence && intelligence.Tick.Value <= snapshot.Tick.Value)
            foreach (IntelligenceContact contact in intelligence.Contacts)
                if (contact.IsIdentified && !BattlefieldContactIdentity.IsBuilding(contact.IdentityKey) && Units.TryGet(new(contact.IdentityKey), out UnitDefinition? unit) &&
                    UnitGroups.Of(unit!) is var group && !_met[(int)group])
                {
                    _met[(int)group] = true;
                    if (enabled) _waiting.Enqueue(group);
                }

        ulong tick = snapshot.Tick.Value;
        if (Current is not null && tick >= _since + ShownSeconds / snapshot.TickDuration.TotalSeconds) Current = null;
        if (Current is null && _waiting.TryDequeue(out UnitGroup next)) (Current, _since) = (next, tick);
    }

    internal void Close() => Current = null;
}
