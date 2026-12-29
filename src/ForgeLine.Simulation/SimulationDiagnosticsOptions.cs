namespace ForgeLine.Simulation;

public sealed class SimulationDiagnosticsOptions
{
    public bool Enabled { get; init; }

    public bool TrackPhaseTiming { get; init; }

    /// <summary>
    /// Receives the time and the memory of each run of a system, including the jobs that it waited for. Nothing is
    /// measured without it.
    /// </summary>
    public Action<ISimulationSystem, TimeSpan, long>? SystemObserver { get; init; }
}
