using ForgeLine.Presentation;
using ForgeLine.Simulation;

namespace ForgeLine.Client;

internal readonly record struct ClientSimulationTelemetry(
    SimulationSessionId SessionId,
    ulong CompletedTicks,
    RuntimeSimulationState State)
{
    internal OwnerWorkloadSnapshot Workload { get; init; }
    /// <summary>Requested host speed. Zero in a default value means normal speed.</summary>
    internal double Speed { get; init; }
}
