using System.Collections.Concurrent;
using ForgeLine.Navigation;

namespace ForgeLine.Game;

/// <summary>
/// Finished routes, handed over in the order in which they were asked for. Workers finish in any order, and a match may
/// not depend on it.
/// </summary>
internal sealed class CompletedPaths
{
    private readonly ConcurrentQueue<(ulong Turn, NavigationPathResult Result)> _finished = new();
    private readonly PriorityQueue<NavigationPathResult, ulong> _ordered = new();
    private ulong _turns;

    /// <summary>Takes the next turn. Only the simulation may call this, before it hands the search to a worker.</summary>
    internal ulong Reserve() => _turns++;

    /// <summary>Hands over a finished route from any thread.</summary>
    internal void Add(ulong turn, in NavigationPathResult result) => _finished.Enqueue((turn, result));

    /// <summary>Hands over a route that the simulation finished itself.</summary>
    internal void Add(in NavigationPathResult result) => Add(Reserve(), result);

    /// <summary>Takes the oldest finished route. All workers must have finished.</summary>
    internal bool TryTake(out NavigationPathResult result)
    {
        while (_finished.TryDequeue(out (ulong Turn, NavigationPathResult Result) next)) _ordered.Enqueue(next.Result, next.Turn);
        return _ordered.TryDequeue(out result, out _);
    }
}
