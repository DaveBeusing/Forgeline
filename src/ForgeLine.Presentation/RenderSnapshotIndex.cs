using ForgeLine.Core;

namespace ForgeLine.Presentation;

/// <summary>Finds an entity in the current snapshot, and its place in the one before.</summary>
internal sealed class RenderSnapshotIndex
{
    private int[] _previousIndices = [];
    private PresentationSnapshot? _currentSnapshot;
    private bool _currentOrdered, _orderPrepared;
    // Number of entries if every one names its own index, otherwise -1.
    private int _unmoved = -1;
    private int[] _currentOrder = [], _previousOrder = [], _sortScratch = [];

    internal long RetainedBytes => ((long)_previousIndices.Length + _currentOrder.Length + _previousOrder.Length + _sortScratch.Length) * sizeof(int);
    public int PreviousIndex(int index) => _previousIndices[index];
    internal void Rebuild(PresentationSnapshot current, PresentationSnapshot? previous)
    {
        int count = current.InstanceCount;
        SnapshotIdentityOrder.Ensure(ref _previousIndices, count);
        SnapshotIdentityOrder.Trim(ref _currentOrder, count);
        SnapshotIdentityOrder.Trim(ref _previousOrder, previous?.InstanceCount ?? 0);
        SnapshotIdentityOrder.Trim(ref _sortScratch, count);
        _currentSnapshot = current;
        _orderPrepared = false;
        bool follows = previous is not null && previous.SessionId == current.SessionId && current.Changes?.Follows(previous.Changes) == true;
        if (follows && current.Changes!.KeepsOrder && _unmoved == count) return;
        _unmoved = follows && current.Changes!.KeepsOrder ? count : -1;
        if (previous is null || previous.SessionId != current.SessionId)
            _previousIndices.AsSpan(0, count).Fill(-1);
        else if (follows) FollowRuns(current.Changes!, count);
        else Match(current, previous, count);
    }

    // The extractor has already compared both ticks.
    private void FollowRuns(InstanceChanges changes, int count)
    {
        Span<int> indices = _previousIndices.AsSpan(0, count);
        int filled = 0;
        foreach (InstanceRun run in changes.Runs)
        {
            indices[filled..run.Index].Fill(-1);
            filled = run.Index + run.Length;
            for (int index = run.Index, previous = run.PreviousIndex; index < filled; index++, previous++) indices[index] = previous;
        }
        indices[filled..].Fill(-1);
    }

    private void Match(PresentationSnapshot current, PresentationSnapshot previous, int count)
    {
        PrepareOrder(current);
        bool previousOrdered = SnapshotIdentityOrder.IsStrictlyOrdered(previous);
        int predecessorCount = previousOrdered ? previous.InstanceCount :
            SnapshotIdentityOrder.PrepareSearchable(previous, ref _previousOrder);
        int predecessor = 0;
        for (int ordered = 0; ordered < count; ordered++)
        {
            int index = _currentOrdered ? ordered : _currentOrder[ordered];
            var entity = current.GetCore(index).Entity;
            while (predecessor < predecessorCount && previous.GetCore(
                previousOrdered ? predecessor : _previousOrder[predecessor]).Entity.CompareTo(entity) < 0)
                predecessor++;
            int candidate = predecessor == predecessorCount ? -1 :
                previousOrdered ? predecessor : _previousOrder[predecessor];
            _previousIndices[index] = candidate >= 0 && previous.GetCore(candidate).Entity == entity ? candidate : -1;
        }
    }

    internal int FindCurrent(EntityId entity)
    {
        if (_currentSnapshot is not { } snapshot) return -1;
        if (TryFindBySection(snapshot.Instances, entity, out int found)) return found;
        PrepareOrder(snapshot);
        if (_currentOrdered) return Find(snapshot, entity);
        int low = 0, high = snapshot.InstanceCount - 1;
        while (low <= high)
        {
            int middle = low + (high - low) / 2;
            int index = _currentOrder[middle];
            int comparison = snapshot.GetCore(index).Entity.CompareTo(entity);
            if (comparison == 0)
            {
                // Unique current identities use the already prepared permutation.
                // Ambiguous keys retain the original binary-search reachability/tie.
                bool duplicate = middle > 0 && snapshot.GetCore(_currentOrder[middle - 1]).Entity == entity ||
                    middle + 1 < snapshot.InstanceCount && snapshot.GetCore(_currentOrder[middle + 1]).Entity == entity;
                return duplicate ? Find(snapshot, entity) : index;
            }
            if (comparison < 0) low = middle + 1; else high = middle - 1;
        }
        return -1;
    }

    // What the extractor publishes ascends within every section, so nothing has to be sorted for a search.
    private static bool TryFindBySection(RenderInstanceList instances, EntityId entity, out int found)
    {
        found = -1;
        int start = 0;
        foreach (RenderInstanceList.Section section in instances.Sections)
        {
            if (!section.Ascends) return false;
            int low = 0, high = section.Count - 1;
            while (low <= high)
            {
                int middle = low + (high - low) / 2;
                int comparison = section[middle].Entity.CompareTo(entity);
                if (comparison == 0)
                {
                    if (found >= 0) return false;
                    found = start + middle;
                    break;
                }
                if (comparison < 0) low = middle + 1; else high = middle - 1;
            }
            start += section.Count;
        }
        return true;
    }

    private void PrepareOrder(PresentationSnapshot snapshot)
    {
        if (_orderPrepared) return;
        _currentOrdered = SnapshotIdentityOrder.Prepare(snapshot, ref _currentOrder, ref _sortScratch);
        _orderPrepared = true;
    }

    private static int Find(PresentationSnapshot snapshot, EntityId entity)
    {
        int low = 0, high = snapshot.InstanceCount - 1;
        while (low <= high)
        {
            int middle = low + (high - low) / 2;
            int comparison = snapshot.GetCore(middle).Entity.CompareTo(entity);
            if (comparison == 0) return middle;
            if (comparison < 0) low = middle + 1; else high = middle - 1;
        }
        return -1;
    }
}
