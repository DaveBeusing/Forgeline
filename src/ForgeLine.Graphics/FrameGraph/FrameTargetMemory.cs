namespace ForgeLine.Graphics;

/// <summary>Places targets into one block of memory. Targets that are never needed at the same time may lie on top of each other.</summary>
internal sealed class FrameTargetMemory
{
    internal readonly record struct Request(long Bytes, long Alignment);

    private readonly (long Offset, long Bytes)[] _places;

    private FrameTargetMemory((long, long)[] places, long total, long separate) { _places = places; TotalBytes = total; SeparateBytes = separate; }

    /// <summary>Size of the whole block.</summary>
    internal long TotalBytes { get; }
    /// <summary>What the same targets would need without sharing.</summary>
    internal long SeparateBytes { get; }
    internal long OffsetOf(int target) => _places[target].Offset;

    internal bool Overlap(int first, int second)
    {
        var (a, b) = (_places[first], _places[second]);
        return first != second && a.Bytes > 0 && b.Bytes > 0 && a.Offset < b.Offset + b.Bytes && b.Offset < a.Offset + a.Bytes;
    }

    /// <summary>External and unused targets take no memory, whatever their request says.</summary>
    internal static FrameTargetMemory Place(FrameGraph graph, ReadOnlySpan<Request> requests, bool share = true)
    {
        if (requests.Length != graph.Targets.Count) throw new ArgumentException("Every target needs one request.", nameof(requests));
        var places = new (long Offset, long Bytes)[requests.Length];
        var open = new List<int>();
        for (int i = 0; i < requests.Length; i++)
            if (!graph.Targets[i].External && graph.LifetimeOf(i).First >= 0)
            {
                if (requests[i].Bytes <= 0 || !long.IsPow2(requests[i].Alignment))
                    throw new ArgumentOutOfRangeException(nameof(requests));
                open.Add(i);
                places[i].Bytes = requests[i].Bytes;
            }
        // Large targets first: small ones fit into what they leave.
        Request[] wanted = requests.ToArray();
        open.Sort((left, right) => wanted[left].Bytes == wanted[right].Bytes ? left.CompareTo(right) : wanted[right].Bytes.CompareTo(wanted[left].Bytes));
        long total = 0, separate = 0;
        for (int i = 0; i < open.Count; i++)
        {
            int target = open[i];
            long offset = 0;
            bool moved = true;
            while (moved)
            {
                moved = false;
                offset = Align(offset, wanted[target].Alignment);
                for (int other = 0; other < i; other++)
                {
                    var place = places[open[other]];
                    if ((share && !NeededTogether(graph, target, open[other])) || offset >= place.Offset + place.Bytes ||
                        place.Offset >= offset + wanted[target].Bytes) continue;
                    offset = place.Offset + place.Bytes;
                    moved = true;
                }
            }
            places[target].Offset = offset;
            total = Math.Max(total, checked(offset + wanted[target].Bytes));
            separate = checked(Align(separate, wanted[target].Alignment) + wanted[target].Bytes);
        }
        return new(places, total, separate);
    }

    private static bool NeededTogether(FrameGraph graph, int first, int second)
    {
        if (graph.Targets[first].KeepAfterFrame || graph.Targets[second].KeepAfterFrame) return true;
        var (a, b) = (graph.LifetimeOf(first), graph.LifetimeOf(second));
        return a.First <= b.Last && b.First <= a.Last;
    }

    private static long Align(long value, long alignment) => checked(value + alignment - 1) & -alignment;
}
