namespace ForgeLine.Graphics;

/// <summary>
/// The checked order of one frame. It holds no native objects and is only built again when settings or size change.
/// </summary>
internal sealed class FrameGraph
{
    internal readonly record struct TargetUse(int Target, FrameTargetUse Use, bool Fresh);

    private readonly int[] _positions;
    private readonly TargetUse[][] _uses;
    private readonly (int First, int Last)[] _lifetimes;

    private FrameGraph(FrameGraphTarget[] targets, FrameGraphPassDeclaration[] order, int[] positions,
        TargetUse[][] uses, (int, int)[] lifetimes)
    {
        Targets = targets; Order = order; _positions = positions; _uses = uses; _lifetimes = lifetimes;
    }

    internal IReadOnlyList<FrameGraphTarget> Targets { get; }
    /// <summary>The passes in execution order, without the dropped ones.</summary>
    internal IReadOnlyList<FrameGraphPassDeclaration> Order { get; }

    /// <summary>Place of a declared pass in the frame, or -1 if its result is not used.</summary>
    internal int PositionOf(int pass) => _positions[pass];
    internal ReadOnlySpan<TargetUse> UsesOf(int pass) => _uses[pass];
    /// <summary>First and last place that needs the target. The first is -1 if nothing does.</summary>
    internal (int First, int Last) LifetimeOf(int target) => _lifetimes[target];

    internal bool Declares(int pass, int target)
    {
        foreach (TargetUse use in _uses[pass])
            if (use.Target == target) return true;
        return false;
    }

    internal static FrameGraph Build(FrameGraphBuilder builder)
    {
        FrameGraphTarget[] targets = [.. builder.Targets];
        FrameGraphPassDeclaration[] passes = [.. builder.Passes];
        int[][] producers = FindProducers(targets, passes);
        bool[] used = FindUsed(passes, producers);
        FrameGraphPassDeclaration[] order = Sort(targets, passes, used);

        int[] positions = new int[passes.Length];
        Array.Fill(positions, -1);
        for (int i = 0; i < order.Length; i++) positions[order[i].Index] = i;
        var lifetimes = new (int First, int Last)[targets.Length];
        Array.Fill(lifetimes, (-1, -1));
        for (int i = 0; i < order.Length; i++)
            foreach (var access in order[i].Accesses)
            {
                ref var lifetime = ref lifetimes[access.Content.Target];
                lifetime = (lifetime.First < 0 ? i : lifetime.First, i);
            }
        TargetUse[][] uses = Array.ConvertAll(passes, static pass =>
            pass.Accesses.Select(static access => new TargetUse(access.Content.Target, access.Use, !access.NeedsPrevious)).ToArray());
        return new(targets, order, positions, uses, lifetimes);
    }

    // producers[target][number - 1] is the pass that writes this content.
    private static int[][] FindProducers(FrameGraphTarget[] targets, FrameGraphPassDeclaration[] passes)
    {
        var producers = new Dictionary<FrameTargetContent, int>();
        foreach (var pass in passes)
            foreach (var access in pass.Accesses)
            {
                if ((uint)access.Content.Target >= (uint)targets.Length)
                    throw new InvalidOperationException($"Pass '{pass.Name}' uses a target that was not declared.");
                if (access.Writes && !producers.TryAdd(access.Content, pass.Index))
                    throw new InvalidOperationException($"Passes '{passes[producers[access.Content]].Name}' and '{pass.Name}' both write " +
                        $"content {access.Content.Number} of '{targets[access.Content.Target].Name}'.");
            }
        foreach (var pass in passes)
            foreach (var access in pass.Accesses)
            {
                int needed = access.Writes ? access.Content.Number - 1 : access.Content.Number;
                if (needed > 0 && !producers.ContainsKey(new(access.Content.Target, needed)))
                    throw new InvalidOperationException($"Pass '{pass.Name}' needs content {needed} of " +
                        $"'{targets[access.Content.Target].Name}', but no pass writes it.");
                if (access.Writes && access.NeedsPrevious && needed == 0)
                    throw new InvalidOperationException($"Pass '{pass.Name}' changes '{targets[access.Content.Target].Name}' before any pass writes it.");
            }
        var result = new int[targets.Length][];
        for (int target = 0; target < targets.Length; target++)
        {
            var numbers = new List<int>();
            while (producers.TryGetValue(new(target, numbers.Count + 1), out int pass)) numbers.Add(pass);
            result[target] = [.. numbers];
        }
        return result;
    }

    // A pass stays when its result leaves the frame, directly or through other passes that stay.
    private static bool[] FindUsed(FrameGraphPassDeclaration[] passes, int[][] producers)
    {
        var used = new bool[passes.Length];
        var open = new Stack<int>();
        foreach (var pass in passes)
            if (pass.LeavesTheFrame) { used[pass.Index] = true; open.Push(pass.Index); }
        while (open.TryPop(out int index))
            foreach (var access in passes[index].Accesses)
            {
                if (!access.NeedsPrevious) continue;
                int number = access.Writes ? access.Content.Number - 1 : access.Content.Number;
                int producer = producers[access.Content.Target][number - 1];
                if (!used[producer]) { used[producer] = true; open.Push(producer); }
            }
        return used;
    }

    // Readers of a content come after its writer and before the writer of any later content. Ties keep the declared order.
    private static FrameGraphPassDeclaration[] Sort(FrameGraphTarget[] targets, FrameGraphPassDeclaration[] passes, bool[] used)
    {
        var after = new HashSet<int>[passes.Length];
        var waiting = new int[passes.Length];
        for (int i = 0; i < passes.Length; i++) after[i] = [];
        for (int target = 0; target < targets.Length; target++)
        {
            // Writing content n takes step 2n, reading it step 2n + 1.
            var steps = new List<(int Step, int Pass)>();
            foreach (var pass in passes)
                if (used[pass.Index])
                    foreach (var access in pass.Accesses)
                        if (access.Content.Target == target) steps.Add((access.Content.Number * 2 + (access.Writes ? 0 : 1), pass.Index));
            foreach (var early in steps)
                foreach (var late in steps)
                    if (early.Step < late.Step && after[early.Pass].Add(late.Pass)) waiting[late.Pass]++;
        }
        var ready = new PriorityQueue<int, int>();
        int count = 0;
        for (int i = 0; i < passes.Length; i++)
            if (used[i]) { count++; if (waiting[i] == 0) ready.Enqueue(i, i); }
        var order = new List<FrameGraphPassDeclaration>(count);
        while (ready.TryDequeue(out int index, out _))
        {
            order.Add(passes[index]);
            foreach (int next in after[index])
                if (--waiting[next] == 0) ready.Enqueue(next, next);
        }
        if (order.Count != count)
            throw new InvalidOperationException("These passes wait for each other: " +
                string.Join(", ", passes.Where(pass => used[pass.Index] && !order.Contains(pass)).Select(static pass => $"'{pass.Name}'")) + ".");
        return [.. order];
    }
}
