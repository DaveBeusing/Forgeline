using System.Runtime.CompilerServices;

namespace ForgeLine.Graphics;

/// <summary>Parts of a frame with their own graphics time. Append new parts before <see cref="Other"/>.</summary>
public enum GraphicsTimingPass
{
    TerrainShadows,
    ObjectShadows,
    VegetationShadows,
    Terrain,
    Vegetation,
    Objects,
    Particles,
    Composition,
    Overlay,
    AmbientOcclusion,
    /// <summary>Motion of moving objects and the blend with earlier pictures.</summary>
    TemporalAntialiasing,
    /// <summary>Clears, barriers and draws that no part has claimed.</summary>
    Other
}

/// <summary>Graphics time per part of one completed frame. The parts follow each other without gaps, so they add up to the frame.</summary>
public struct GraphicsPassTimings : IEquatable<GraphicsPassTimings>
{
    public const int PassCount = (int)GraphicsTimingPass.Other + 1;

    [InlineArray(PassCount)]
    private struct Values { private double _first; }

    private Values _milliseconds;

    /// <summary>Submission fence of the measured frame, zero while nothing was measured.</summary>
    public ulong SubmissionFence { get; init; }
    public readonly bool Available => SubmissionFence != 0;

    public double this[GraphicsTimingPass pass]
    {
        readonly get => _milliseconds[Index(pass)];
        internal set => _milliseconds[Index(pass)] = value;
    }

    /// <summary>The three shadow parts together, as listed in the frame budget.</summary>
    public readonly double Shadows => this[GraphicsTimingPass.TerrainShadows] + this[GraphicsTimingPass.ObjectShadows] +
        this[GraphicsTimingPass.VegetationShadows];

    public readonly double TotalMilliseconds
    {
        get
        {
            double total = 0;
            for (int i = 0; i < PassCount; i++) total += _milliseconds[i];
            return total;
        }
    }

    public readonly bool Equals(GraphicsPassTimings other) => SubmissionFence == other.SubmissionFence &&
        ((ReadOnlySpan<double>)_milliseconds).SequenceEqual(other._milliseconds);
    public override readonly bool Equals(object? obj) => obj is GraphicsPassTimings other && Equals(other);
    public override readonly int GetHashCode() => HashCode.Combine(SubmissionFence, TotalMilliseconds);
    public static bool operator ==(GraphicsPassTimings left, GraphicsPassTimings right) => left.Equals(right);
    public static bool operator !=(GraphicsPassTimings left, GraphicsPassTimings right) => !left.Equals(right);

    private static int Index(GraphicsTimingPass pass) => (uint)pass < PassCount ? (int)pass
        : throw new ArgumentOutOfRangeException(nameof(pass));
}

/// <summary>Running totals of work that can make a single frame slow. Read them before and after a frame.</summary>
public readonly record struct GraphicsWorkTotals(long PipelinesCreated, double PipelineMilliseconds, long BuffersCreated,
    long TexturesUploaded, long ShadersCompiled);

/// <summary>Always available observation of finished frames. Reading allocates nothing and does not wait for the graphics card.</summary>
public interface IGraphicsFrameObservation
{
    ulong LastSubmittedFence { get; }
    GraphicsWorkTotals WorkTotals { get; }
    /// <summary>Finds one of the last completed frames. False while it is still running, was not measured or is too old.</summary>
    bool TryGetPassTimings(ulong submissionFence, out GraphicsPassTimings timings);
    /// <summary>Asks the adapter for its memory budget. Intended for rare use, not for every frame.</summary>
    GraphicsMemoryDiagnostics SampleMemoryBudget();
    /// <summary>What the graphics memory of this device is used for.</summary>
    GraphicsMemoryUse MemoryUse => default;
}
