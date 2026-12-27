using System.Buffers;
using System.Numerics;

namespace ForgeLine.Presentation.RenderSubmission;

// Device budgets count submitted parts, not simulation vehicles. A root is atomic.
internal readonly struct ShadowRootBudget : IDisposable
{
    private readonly int[] _costs;
    private readonly bool[] _eligible, _selected;
    private readonly ulong[] _priorities;
    private readonly ushort[] _sizes;
    private readonly int _count;
    internal ShadowRootBudget(PresentationSnapshot snapshot)
    {
        _count = snapshot.InstanceCount;
        _costs = ArrayPool<int>.Shared.Rent(_count);
        _eligible = ArrayPool<bool>.Shared.Rent(_count); _selected = ArrayPool<bool>.Shared.Rent(_count);
        _priorities = ArrayPool<ulong>.Shared.Rent(_count);
        _sizes = ArrayPool<ushort>.Shared.Rent(_count); _sizes.AsSpan(0, _count).Clear();
        _costs.AsSpan(0, _count).Clear(); _selected.AsSpan(0, _count).Clear(); _eligible.AsSpan(0, _count).Fill(true);
        for (int i = 0; i < _count; i++)
        {
            ref readonly InstanceCore root = ref snapshot.GetCore(i);
            uint identity = root.Entity.IsValid ? root.Entity.Index * 16777619u ^ root.Entity.Generation : root.Features.DebugIdentity;
            identity ^= identity >> 16; identity *= 0x7feb352d; identity ^= identity >> 15; identity *= 0x846ca68b; identity ^= identity >> 16;
            _priorities[i] = ((ulong)(identity >> 16) << 32) | (uint)i;
        }
    }
    internal void IncludePart(int root, bool drawAvailable, float diameter)
    {
        _costs[root]++; _eligible[root] &= drawAvailable;
        // The upper half of a positive float sorts like the number itself. Its coarse steps, below one percent, keep the
        // order calm while the camera moves.
        if (diameter > 0) _sizes[root] = Math.Max(_sizes[root], (ushort)(BitConverter.SingleToUInt32Bits(diameter) >> 16));
    }
    internal int Select(int parts)
    {
        long total = 0;
        for (int i = 0; i < _count; i++) if (_eligible[i]) total += _costs[i];
        int roots = 0;
        if (total <= parts)
        {
            for (int i = 0; i < _count; i++)
                if (_eligible[i] && _costs[i] > 0) { _selected[i] = true; roots++; }
            return roots;
        }
        // Large objects first. Among equal sizes the identity spreads the losses over the picture.
        // Only the sizes that are reached before the budget is used up have to be sorted.
        int smallest = ushort.MaxValue, largest = 0;
        for (int i = 0; i < _count; i++)
        {
            if (!_eligible[i] || _costs[i] == 0) continue;
            _priorities[i] |= (ulong)(ushort)~_sizes[i] << 48;
            smallest = Math.Min(smallest, _sizes[i]); largest = Math.Max(largest, _sizes[i]);
        }
        int first = (ushort)~largest, ranges = largest - smallest + 1;
        int[] rentedEnds = ArrayPool<int>.Shared.Rent(ranges + 1);
        ulong[] rentedOrder = ArrayPool<ulong>.Shared.Rent(_count);
        Span<int> ends = rentedEnds.AsSpan(0, ranges + 1);
        Span<ulong> order = rentedOrder.AsSpan(0, _count);
        ends.Clear();
        for (int i = 0; i < _count; i++) if (_eligible[i] && _costs[i] > 0) ends[(int)(_priorities[i] >> 48) - first + 1]++;
        for (int i = 1; i <= ranges; i++) ends[i] += ends[i - 1];
        for (int i = 0; i < _count; i++) if (_eligible[i] && _costs[i] > 0) order[ends[(int)(_priorities[i] >> 48) - first]++] = _priorities[i];
        for (int range = 0, slot = 0; range < ranges && parts > 0; range++)
        {
            if (ends[range] - slot > 1) order[slot..ends[range]].Sort();
            for (; slot < ends[range]; slot++)
            {
                int source = (int)(uint)order[slot];
                int cost = _costs[source];
                if (cost > parts) continue;
                _selected[source] = true; parts -= cost; roots++;
            }
        }
        ArrayPool<int>.Shared.Return(rentedEnds); ArrayPool<ulong>.Shared.Return(rentedOrder);
        return roots;
    }
    internal bool Selected(int source) => _selected[source];
    public void Dispose()
    {
        ArrayPool<int>.Shared.Return(_costs); ArrayPool<bool>.Shared.Return(_eligible);
        ArrayPool<bool>.Shared.Return(_selected); ArrayPool<ulong>.Shared.Return(_priorities);
        ArrayPool<ushort>.Shared.Return(_sizes);
    }
}
