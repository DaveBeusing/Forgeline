using ForgeLine.Presentation;

namespace ForgeLine.Client;

/// <summary>Where the render thread spends a measured frame, and which frames were the slowest.</summary>
internal sealed class ReferenceRenderThreadSamples(int capacity, int threads)
{
    private const int Slowest = 32;

    private readonly record struct Sample(int Frame, double Busy, double Ground, double Objects, double Recording, double Waiting, int Collections);

    private readonly List<Sample> _samples = new(capacity);
    private int _collections = GC.CollectionCount(0);

    /// <param name="milliseconds">The whole frame.</param>
    /// <param name="ground">Preparation of the ground.</param>
    /// <param name="objects">Preparation of everything that stands on it.</param>
    /// <param name="waiting">Part of the frame that waits for the graphics card or the screen.</param>
    internal void Add(double milliseconds, double ground, double objects, double waiting)
    {
        int collections = GC.CollectionCount(0);
        double busy = Math.Max(0, milliseconds - waiting);
        _samples.Add(new(_samples.Count, busy, ground, objects, Math.Max(0, busy - ground - objects), waiting, collections - _collections));
        _collections = collections;
    }

    internal object Report(KeptShadows shadows) => new
    {
        threads,
        busy = Of(static x => x.Busy), ground = Of(static x => x.Ground), objects = Of(static x => x.Objects),
        recording = Of(static x => x.Recording), waiting = Of(static x => x.Waiting),
        keptShadows = new { renewed = shadows.Renewals, usedAgain = shadows.Reuses },
        slowest = _samples.OrderByDescending(static x => x.Busy).ThenBy(static x => x.Frame).Take(Slowest).ToArray()
    };

    private object Of(Func<Sample, double> part) => VisualReferenceCapture.Distribution([.. _samples.Select(part)]);
}
