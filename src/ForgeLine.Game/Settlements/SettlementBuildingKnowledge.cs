using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Only a witnessed transition has a causal time. Discovery never discloses an unseen impact's age.</summary>
public readonly record struct KnownSettlementBuilding(int ObjectIndex, SettlementBuildingStage Stage,
    ulong ObservedAtTick, ulong? WitnessedAtTick);
public readonly record struct SettlementBuildingChunkRevision(ChunkCoordinate Chunk, ulong Revision);

/// <summary>Immutable faction-owned values. Contains no live health, navigation or intelligence reference.</summary>
public sealed record SettlementBuildingKnowledgeSnapshot(FactionId Faction, IReadOnlyList<KnownSettlementBuilding> Buildings,
    IReadOnlyList<SettlementBuildingChunkRevision> Chunks, ulong Revision)
{
    public KnownSettlementBuilding Get(int objectIndex)
    {
        int low = 0, high = Buildings.Count - 1;
        while (low <= high)
        {
            int middle = (low + high) >> 1;
            KnownSettlementBuilding value = Buildings[middle];
            if (value.ObjectIndex == objectIndex) return value;
            if (value.ObjectIndex < objectIndex) low = middle + 1; else high = middle - 1;
        }
        return new(objectIndex, SettlementBuildingStage.Intact, 0, null);
    }

    public ulong ChunkRevision(ChunkCoordinate chunk)
    {
        foreach (var value in Chunks) if (value.Chunk == chunk) return value.Revision;
        return 0;
    }
}

/// <summary>Monotonic observed conditions, reconstructed with commands even when no presentation observer exists.</summary>
public sealed class SettlementBuildingKnowledge : ISimulationSystem
{
    private readonly SettlementBuildingState _buildings;
    private readonly FactionIntelligenceStore _intelligence;
    private readonly (FactionId Faction, State State)[] _factions;
    private readonly Dictionary<int, ChunkCoordinate> _chunks;

    public SettlementBuildingKnowledge(SettlementBuildingState buildings, SettlementPlan plan,
        FactionIntelligenceStore intelligence, IEnumerable<FactionId> factions)
    {
        ArgumentNullException.ThrowIfNull(buildings);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(intelligence);
        ArgumentNullException.ThrowIfNull(factions);
        _buildings = buildings; _intelligence = intelligence;
        _factions = factions.Distinct().OrderBy(faction => faction.Value)
            .Select(faction => faction.IsSpecified ? (faction, new State()) :
                throw new ArgumentException("Observed settlement conditions require a faction.", nameof(factions))).ToArray();
        // Match the existing decoration chunk ownership exactly; do not change authored identities.
        _chunks = buildings.Buildings.ToDictionary(building => building.ObjectIndex, building =>
        {
            var item = plan.Objects[building.ObjectIndex];
            return new ChunkCoordinate(item.X / 256_000, item.Z / 256_000);
        });
    }

    public SimulationPhase Phase => SimulationPhase.SnapshotEvents;
    public bool HasKnownChanges => _factions.Any(faction => faction.State.Buildings.Count > 0);

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        foreach (var building in _buildings.Buildings)
        {
            SettlementBuildingStage stage = _buildings.GetCondition(building.ObjectIndex).Stage;
            if (stage == SettlementBuildingStage.Intact) continue;
            foreach (var (faction, state) in _factions)
            {
                if (state.Buildings.TryGetValue(building.ObjectIndex, out var previous) && previous.Stage == stage) continue;
                if (!SeesFootprint(faction, building.Bounds)) continue;
                ulong changed = _buildings.StageChangedAtTick(building.ObjectIndex);
                state.Buildings[building.ObjectIndex] = new(building.ObjectIndex, stage, context.Tick.Value,
                    changed != 0 && changed == context.Tick.Value ? changed : null);
                ChunkCoordinate chunk = _chunks[building.ObjectIndex];
                state.Chunks[chunk] = state.Chunks.GetValueOrDefault(chunk) + 1;
                state.Revision++; state.Snapshot = null;
            }
        }
    }

    public SettlementBuildingKnowledgeSnapshot Capture(FactionId faction)
    {
        foreach (var (knownFaction, state) in _factions)
            if (knownFaction == faction)
                return state.Snapshot ??= new(faction, Array.AsReadOnly(state.Buildings.Values.ToArray()),
                    Array.AsReadOnly(state.Chunks.OrderBy(pair => pair.Key.Z).ThenBy(pair => pair.Key.X)
                        .Select(pair => new SettlementBuildingChunkRevision(pair.Key, pair.Value)).ToArray()), state.Revision);
        throw new ArgumentOutOfRangeException(nameof(faction));
    }

    public SettlementBuildingKnowledgeSnapshot[] CaptureAuthoritative() =>
        _factions.Select(faction => Capture(faction.Faction)).ToArray();

    private bool SeesFootprint(FactionId faction, AxisAlignedBounds bounds)
    {
        var first = _intelligence.WorldToCell(bounds.Minimum);
        // Maximum lies on the outer edge; touching the next cell does not add a visible surface.
        var last = _intelligence.WorldToCell(new Vector3(MathF.BitDecrement(bounds.Maximum.X), bounds.Maximum.Y,
            MathF.BitDecrement(bounds.Maximum.Z)));
        for (int z = first.Z; z <= last.Z; z++) for (int x = first.X; x <= last.X; x++)
            if (_intelligence.GetTerrainState(faction, new(x, z)) != IntelligenceState.Visible) return false;
        return true;
    }

    private sealed class State
    {
        internal readonly SortedDictionary<int, KnownSettlementBuilding> Buildings = new();
        internal readonly Dictionary<ChunkCoordinate, ulong> Chunks = new();
        internal ulong Revision;
        internal SettlementBuildingKnowledgeSnapshot? Snapshot;
    }
}
