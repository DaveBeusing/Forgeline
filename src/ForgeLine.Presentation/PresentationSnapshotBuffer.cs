using System.Diagnostics;

namespace ForgeLine.Presentation;

public sealed class PresentationSnapshotBuffer
{
    private PresentationSnapshot? _latest;
    private long _extractionTicks, _publicationTicks;

    /// <summary>Time the simulation thread needed to build the latest snapshot.</summary>
    public double LastExtractionMilliseconds => Milliseconds(ref _extractionTicks);
    /// <summary>Time the simulation thread needed to hand over the latest snapshot.</summary>
    public double LastPublicationMilliseconds => Milliseconds(ref _publicationTicks);

    internal void Publish(PresentationSnapshot snapshot, long extractionStarted)
    {
        long publicationStarted = Stopwatch.GetTimestamp();
        Publish(snapshot);
        Volatile.Write(ref _extractionTicks, publicationStarted - extractionStarted);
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
