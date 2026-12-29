using System.Runtime.ExceptionServices;

namespace ForgeLine.World;

/// <summary>Runs independent work per chunk on several processor cores. The results keep their order, so nothing depends on the number of cores.</summary>
public static class ChunkWork
{
    // One core stays free for the window that waits for a map.
    private static readonly int Workers = Math.Max(1, Environment.ProcessorCount - 1);

    public static T[] Run<T>(int count, Func<int, T> work, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentNullException.ThrowIfNull(work);
        var results = new T[count];
        try
        {
            Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Workers, CancellationToken = cancellationToken },
                index => results[index] = work(index));
        }
        catch (AggregateException error)
        {
            // Callers see the same exception as from a plain loop.
            ExceptionDispatchInfo.Throw(error.InnerExceptions[0]);
        }
        return results;
    }
}
