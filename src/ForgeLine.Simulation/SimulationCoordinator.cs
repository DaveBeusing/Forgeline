using ForgeLine.Ecs;
using ForgeLine.Jobs;

namespace ForgeLine.Simulation;

public sealed class SimulationCoordinator
{
    private readonly SimulationContext _context;
    private readonly SimulationCommandSchedule _commands = new();
    private readonly SimulationSystemPipeline _systems;
    private readonly List<ISimulationTickObserver> _tickObservers = new();
    private ulong _commandsProcessed;
    private ulong _systemInvocations;
    private int _peakPendingCommands;

    public SimulationCoordinator(
        int ticksPerSecond = FixedTickClock.DefaultTicksPerSecond,
        ulong seed = 1,
        int initialEntityCapacity = 256,
        JobScheduler? jobScheduler = null,
        SimulationDiagnosticsOptions? diagnosticsOptions = null)
    {
        SessionId = SimulationSessionId.Allocate();
        Clock = new FixedTickClock(ticksPerSecond);
        var entities = new EntityRegistry(initialEntityCapacity);
        Random = new SimulationRandom(seed);
        _context = new SimulationContext(entities, Random, jobScheduler);
        Diagnostics = new SimulationDiagnostics(diagnosticsOptions);
        _systems = new SimulationSystemPipeline { Observer = diagnosticsOptions?.SystemObserver };
    }

    public SimulationSessionId SessionId { get; }

    public event Action<SimulationCommandEnvelope>? CommandSubmitted;

    public event Action<ISimulationCommand, SimulationTick>? ControlCommandExecuting;

    public FixedTickClock Clock { get; }

    public SimulationRandom Random { get; }

    public EntityRegistry Entities => _context.Entities;

    public SimulationJobs Jobs => _context.Jobs;

    public SimulationDiagnostics Diagnostics { get; }

    public SimulationTick CurrentTick => Clock.CurrentTick;

    public int PendingCommandCount => _commands.PendingCount;

    public int RegisteredSystemCount => _systems.SystemCount;

    public int RegisteredTickObserverCount => _tickObservers.Count;

    public SimulationLoopMetrics Metrics =>
        new(
            CurrentTick.Value,
            _commandsProcessed,
            _systemInvocations,
            _commands.PendingCount,
            _peakPendingCommands);

    public void RegisterSystem(ISimulationSystem system)
    {
        _systems.Register(system);
    }

    public void RegisterTickObserver(ISimulationTickObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);

        if (CurrentTick != SimulationTick.Zero)
        {
            throw new InvalidOperationException(
                "Simulation tick observers must be registered before ticking starts.");
        }

        AttachTickObserver(observer);
    }

    public void AttachTickObserver(ISimulationTickObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);

        _tickObservers.Add(observer);
    }

    public SimulationCommandEnvelope SubmitCommand(
        ISimulationCommand command,
        SimulationTick targetTick,
        SimulationCommandSource source = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (targetTick.Value <= CurrentTick.Value)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetTick),
                targetTick,
                "Commands must target a simulation tick that has not executed yet.");
        }

        SimulationCommandEnvelope envelope = _commands.Enqueue(targetTick, source, command);
        _peakPendingCommands = Math.Max(_peakPendingCommands, _commands.PendingCount);
        CommandSubmitted?.Invoke(envelope);
        return envelope;
    }

    public void ExecuteControlCommand(
        ISimulationCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (CurrentTick == SimulationTick.Zero)
        {
            throw new InvalidOperationException(
                "Control commands require an initialized simulation tick.");
        }

        _systems.Seal();
        _context.Tick = CurrentTick;
        _context.TickDuration = Clock.TickDuration;
        _context.Phase = SimulationPhase.InputCommands;

        ControlCommandExecuting?.Invoke(
            command,
            CurrentTick);
        command.Execute(_context);

        for (int index = 0;
             index < _tickObservers.Count;
             index++)
        {
            _tickObservers[index].OnTickCompleted(
                _context);
        }
    }

    /// <summary>
    /// Lets one observer read the last completed tick again without advancing or recording anything.
    /// The observer must not change authoritative state.
    /// </summary>
    public void ObserveCompletedTick(ISimulationTickObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);

        if (CurrentTick == SimulationTick.Zero)
        {
            throw new InvalidOperationException(
                "No simulation tick has completed yet.");
        }

        _context.Tick = CurrentTick;
        _context.TickDuration = Clock.TickDuration;
        observer.OnTickCompleted(_context);
    }

    public void AdvanceOneTick()
    {
        _systems.Seal();

        SimulationDiagnostics.TickMeasurement measurement = Diagnostics.BeginTick();

        try
        {
            SimulationTick tick = Clock.Advance();
            _context.Tick = tick;
            _context.TickDuration = Clock.TickDuration;

            if (Diagnostics.PhaseTimingEnabled)
            {
                ExecuteTimedTick(tick);
                return;
            }

            ReadOnlySpan<SimulationPhase> phases = SimulationPhaseOrder.All;
            for (int index = 0; index < phases.Length; index++)
            {
                SimulationPhase phase = phases[index];
                _context.Phase = phase;
                if (phase == SimulationPhase.InputCommands)
                    _commandsProcessed += (ulong)_commands.ExecuteForTick(tick, _context);
                _systemInvocations += (ulong)_systems.ExecutePhase(phase, _context);
            }
            for (int index = 0; index < _tickObservers.Count; index++)
                _tickObservers[index].OnTickCompleted(_context);
        }
        finally
        {
            Diagnostics.EndTick(measurement);
        }
    }

    private void ExecuteTimedTick(SimulationTick tick)
    {
        ReadOnlySpan<SimulationPhase> phases = SimulationPhaseOrder.All;
        for (int index = 0; index < phases.Length; index++)
        {
            SimulationPhase phase = phases[index];
            _context.Phase = phase;
            long phaseStarted = Diagnostics.BeginPhase();
            try
            {
                if (phase == SimulationPhase.InputCommands)
                    _commandsProcessed += (ulong)_commands.ExecuteForTick(tick, _context);
                _systemInvocations += (ulong)_systems.ExecutePhase(phase, _context);
            }
            finally
            {
                Diagnostics.EndPhase(phase, phaseStarted);
            }
        }
        long observersStarted = Diagnostics.BeginPhase();
        try
        {
            for (int index = 0; index < _tickObservers.Count; index++)
                _tickObservers[index].OnTickCompleted(_context);
        }
        finally
        {
            Diagnostics.EndTickObservers(observersStarted);
        }
    }

    public ulong RunTicks(ulong tickCount)
    {
        return RunTicks(tickCount, CancellationToken.None);
    }

    public ulong RunTicks(ulong tickCount, CancellationToken cancellationToken)
    {
        ulong executed = 0;

        while (executed < tickCount && !cancellationToken.IsCancellationRequested)
        {
            AdvanceOneTick();
            executed++;
        }

        return executed;
    }
}
