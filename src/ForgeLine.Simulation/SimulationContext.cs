using ForgeLine.Ecs;
using ForgeLine.Jobs;

namespace ForgeLine.Simulation;

public sealed class SimulationContext
{
    internal SimulationContext(
        EntityRegistry entities,
        SimulationRandom random,
        JobScheduler? jobScheduler)
    {
        Entities = entities;
        Random = random;
        Jobs = new SimulationJobs(jobScheduler);
    }

    /// <summary>
    /// A context for code that reads a completed tick from a copy of the entities. It has its own random numbers and
    /// no jobs, so nothing done with it can reach the simulation.
    /// </summary>
    public static SimulationContext ForObservation(EntityRegistry entities, SimulationTick tick, TimeSpan tickDuration)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return new SimulationContext(entities, new SimulationRandom(0), null) { Tick = tick, TickDuration = tickDuration };
    }

    public EntityRegistry Entities { get; }

    public SimulationRandom Random { get; }

    public SimulationJobs Jobs { get; }

    public SimulationTick Tick { get; internal set; }

    public TimeSpan TickDuration { get; internal set; }

    public SimulationPhase Phase { get; internal set; }
}
