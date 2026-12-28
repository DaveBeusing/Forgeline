using ForgeLine.Core;

namespace ForgeLine.Presentation;

[Flags]
public enum InstanceChangeKind : byte
{
    None = 0,
    /// <summary>The instance is new. Everything about it counts as changed.</summary>
    Added = 1,
    /// <summary>Position, rotation or scale.</summary>
    Transform = 2,
    /// <summary>Look or state, for example damage or construction progress.</summary>
    Features = 4,
    /// <summary>Aim or pose. Poses that only follow the clock do not count.</summary>
    Motion = 8
}

public readonly record struct InstanceChange(int Index, InstanceChangeKind Kind);

/// <summary>Instances that stand in the same order as before, starting at another index.</summary>
public readonly record struct InstanceRun(int Index, int PreviousIndex, int Length);

/// <summary>
/// The difference between a snapshot and the one that the same source published directly before. Someone who has that
/// one removes <see cref="Removed"/>, then takes the changed instances out of the new snapshot. Everyone else reads the
/// new snapshot in full: it is always complete.
/// </summary>
public sealed class InstanceChanges
{
    private static long _sources;
    private readonly long _source;
    private readonly InstanceChange[] _changed;
    private readonly EntityId[] _removed;
    private readonly InstanceRun[] _runs;

    internal InstanceChanges(long source, ulong generation, InstanceChange[] changed, EntityId[] removed, InstanceRun[] runs, bool sameOrder)
    {
        _source = source;
        Generation = generation;
        _changed = changed;
        _removed = removed;
        _runs = runs;
        KeepsOrder = sameOrder;
    }

    /// <summary>Counts the snapshots of one source, starting with 1.</summary>
    public ulong Generation { get; }

    /// <summary>Indices refer to the new snapshot and ascend.</summary>
    public ReadOnlySpan<InstanceChange> Changed => _changed;

    public ReadOnlySpan<EntityId> Removed => _removed;

    /// <summary>Where everything stands that was there before. Ascends in both indices.</summary>
    public ReadOnlySpan<InstanceRun> Runs => _runs;

    /// <summary>Every index means the same entity as before.</summary>
    public bool KeepsOrder { get; }

    /// <summary>False after a missed snapshot, another source or a new session. Then the snapshot has to be read in full.</summary>
    public bool Follows(InstanceChanges? previous) =>
        previous is not null && previous._source == _source && Generation == previous.Generation + 1;

    internal static long NewSource() => Interlocked.Increment(ref _sources);
}
