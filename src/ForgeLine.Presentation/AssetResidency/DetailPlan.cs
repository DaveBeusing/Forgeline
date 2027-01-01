namespace ForgeLine.Presentation;

/// <summary>A texture or a mesh whose detail follows the picture.</summary>
internal abstract class StreamedDetail
{
    /// <summary>Levels from the finest, 0, to the coarsest, which always stays.</summary>
    internal int Levels { get; init; }
    internal int Resident { get; set; }
    /// <summary>The level that is being loaded, or -1.</summary>
    internal int Loading { get; set; } = -1;
    internal int Goal { get; set; }
    /// <summary>The largest size on the screen since the last plan and in the last one, in pixels. Zero means unseen.</summary>
    internal float NextSize, Size;
    internal long LastSeen;
    /// <summary>Always in full, because it covers the ground everywhere.</summary>
    internal bool Pinned { get; set; }
    internal abstract long Bytes(int level);
    /// <summary>The level that an object needs whose size was cut in half as often as the bias says.</summary>
    internal abstract int LevelFor(float size, int bias);
    internal int Coarsest => Levels - 1;
}

/// <summary>Decides which levels fit into the budget. It knows nothing of the graphics card.</summary>
internal static class DetailPlan
{
    internal const int MaximumBias = 12;
    /// <summary>What nobody needs yet may fill this share of the budget.</summary>
    private const double SpareShare = .75;

    /// <summary>Sets the goal of every item and returns the bias.</summary>
    internal static int Make(List<StreamedDetail> items, long budget, long number)
    {
        foreach (StreamedDetail item in items)
        {
            item.Size = item.NextSize; item.NextSize = 0;
            if (item.Size > 0) item.LastSeen = number;
        }
        int bias = 0;
        long total;
        for (; ; bias++)
        {
            total = 0;
            foreach (StreamedDetail item in items)
            {
                item.Goal = item.Pinned ? 0 : item.Size > 0 ? Math.Min(item.LevelFor(item.Size, bias), item.Coarsest) : item.Coarsest;
                total += item.Bytes(item.Goal);
            }
            if (total <= budget || bias == MaximumBias) break;
        }

        // What is there already or on its way stays as long as nobody needs its place, the last seen first.
        items.Sort(static (left, right) => right.LastSeen.CompareTo(left.LastSeen) is not 0 and int order ? order : right.Size.CompareTo(left.Size));
        foreach (StreamedDetail item in items)
        {
            int there = item.Loading >= 0 ? item.Loading : item.Resident;
            if (there >= item.Goal) continue;
            long more = item.Bytes(there) - item.Bytes(item.Goal);
            if (total + more > budget) continue;
            total += more; item.Goal = there;
        }
        if (bias > 0) return bias;
        // With room to spare the rest follows before anybody asks for it.
        foreach (StreamedDetail item in items)
        {
            if (item.Goal == 0) continue;
            long more = item.Bytes(0) - item.Bytes(item.Goal);
            if (total + more > budget * SpareShare) continue;
            total += more; item.Goal = 0;
        }
        return bias;
    }

    /// <summary>True if the picture itself needs the level, not only the spare room.</summary>
    internal static bool Needs(StreamedDetail item, int bias) =>
        item.Resident > (item.Pinned ? 0 : item.Size > 0 ? Math.Min(item.LevelFor(item.Size, bias), item.Coarsest) : item.Coarsest);
}
