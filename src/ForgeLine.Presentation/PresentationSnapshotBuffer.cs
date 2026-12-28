using System.Diagnostics;

namespace ForgeLine.Presentation;

public sealed class PresentationSnapshotBuffer
{
    private PresentationSnapshot? _latest;
    private long _extractionTicks, _preparationTicks, _publicationTicks, _skippedTicks;

    /// <summary>Time the simulation thread needed to build the latest snapshot.</summary>
    public double LastExtractionMilliseconds => Milliseconds(ref _extractionTicks);
    /// <summary>Time a worker needed to prepare the latest snapshot. Zero when the simulation thread did it.</summary>
    public double LastPreparationMilliseconds => Milliseconds(ref _preparationTicks);
    /// <summary>Completed ticks that never got a snapshot of their own because a newer one was ready first.</summary>
    public long SkippedTicks => Volatile.Read(ref _skippedTicks);
    /// <summary>Time the hand over of the latest snapshot needed.</summary>
    public double LastPublicationMilliseconds => Milliseconds(ref _publicationTicks);

    internal void Publish(PresentationSnapshot snapshot, long extractionTicks, long preparationTicks, int skippedTicks = 0)
    {
        long publicationStarted = Stopwatch.GetTimestamp();
        Publish(snapshot);
        Volatile.Write(ref _extractionTicks, extractionTicks);
        Volatile.Write(ref _preparationTicks, preparationTicks);
        Interlocked.Add(ref _skippedTicks, skippedTicks);
        Volatile.Write(ref _publicationTicks, Stopwatch.GetTimestamp() - publicationStarted);
    }

    private static double Milliseconds(ref long ticks) => Stopwatch.GetElapsedTime(0, Volatile.Read(ref ticks)).TotalMilliseconds;

    public void Publish(PresentationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Interlocked.Exchange(ref _latest, snapshot);
    }

    public bool TryReadLatest(out PresentationSnapshot snapshot)
    {
        PresentationSnapshot? latest = Volatile.Read(ref _latest);
        if (latest is null)
        {
            snapshot = null!;
            return false;
        }

        snapshot = latest;
        return true;
    }
}
