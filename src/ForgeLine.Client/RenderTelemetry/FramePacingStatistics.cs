using System.Diagnostics;
using System.Globalization;

namespace ForgeLine.Client;

/// <summary>How even the last frames were presented and how old their input was. Milliseconds.</summary>
internal readonly record struct FramePacingSummary(int Frames, double IntervalMedian, double DeviationP95, double InputToPresentP95)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"frames={Frames} intervalMs={IntervalMedian:F2} deviationP95Ms={DeviationP95:F2} inputToPresentP95Ms={InputToPresentP95:F2}");
}

internal sealed class FramePacingStatistics
{
    internal const int Capacity = 512;
    private readonly double[] _intervals = new double[Capacity];
    private readonly double[] _delays = new double[Capacity];
    private readonly double[] _sorted = new double[Capacity];
    private long _previous;
    private int _count;
    private int _next;

    /// <summary>Starts over, so that a pause does not count as an uneven frame.</summary>
    internal void Reset() => (_previous, _count, _next) = (0, 0, 0);

    internal void Add(long inputSampledAt, long presentedAt)
    {
        if (_previous != 0)
        {
            _intervals[_next] = Stopwatch.GetElapsedTime(_previous, presentedAt).TotalMilliseconds;
            _delays[_next] = inputSampledAt == 0 ? 0 : Stopwatch.GetElapsedTime(inputSampledAt, presentedAt).TotalMilliseconds;
            _next = (_next + 1) % Capacity;
            _count = Math.Min(_count + 1, Capacity);
        }
        _previous = presentedAt;
    }

    internal FramePacingSummary Summarize()
    {
        if (_count == 0) return default;
        Span<double> sorted = _sorted.AsSpan(0, _count);
        _intervals.AsSpan(0, _count).CopyTo(sorted);
        sorted.Sort();
        double median = sorted[_count / 2];
        for (int index = 0; index < _count; index++) sorted[index] = Math.Abs(_intervals[index] - median);
        sorted.Sort();
        double deviation = Percentile95(sorted);
        _delays.AsSpan(0, _count).CopyTo(sorted);
        sorted.Sort();
        return new(_count, median, deviation, Percentile95(sorted));
    }

    private static double Percentile95(ReadOnlySpan<double> sorted) => sorted[(int)Math.Ceiling(sorted.Length * .95) - 1];
}
