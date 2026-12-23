# Simulation Runtime

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

<details>
<summary>On this page</summary>

- [Purpose](#purpose)
- [Fixed-Tick Semantics](#fixed-tick-semantics)
- [Canonical Phase Order](#canonical-phase-order)
- [Command Boundary](#command-boundary)
- [Simulation State and ECS](#simulation-state-and-ecs)
- [Parallel Simulation Jobs](#parallel-simulation-jobs)
- [Random Number Ownership](#random-number-ownership)
- [Metrics](#metrics)
- [Headless Execution](#headless-execution)
- [Deterministic-Friendly Contract](#deterministic-friendly-contract)
- [Interactive Execution Owner](#interactive-execution-owner)
  - [Control transitions without gameplay advancement](#control-transitions-without-gameplay-advancement)

</details>

## Purpose

ForgeLine Simulation provides the deterministic-friendly execution boundary shared by interactive and headless game composition.

The runtime owns logical tick progression, explicit simulation phases, command ingestion, simulation-owned random state, ECS access, optional parallel job integration, and lightweight loop metrics. It has no dependency on rendering, audio, UI, windowing, or wall-clock pacing.

## Fixed-Tick Semantics

The default rate is 20 simulation ticks per second.

One logical tick therefore represents 50 ms of simulation time. The rate is configurable for development and tests, but changing the rate changes logical simulation semantics and is not a real-time pacing control.

`FixedTickClock` is purely logical:

- it starts at tick zero before simulation work has executed;
- each call to advance produces the next monotonically increasing positive tick identifier;
- simulation state changes are driven by tick execution rather than elapsed wall-clock time;
- headless execution may advance ticks as quickly as the CPU permits.

The interactive client may later pace tick submission against a platform clock, but wall-clock time must not become a simulation decision input.

## Canonical Phase Order

Every executed tick traverses the following phases in order:

```text
Input Commands
Order Processing
AI Decisions
Navigation Requests
Movement
Sensors
Combat
Damage Resolution
Supply
Logistics
Infrastructure
Production
Economy
Entity Lifecycle
Snapshot / Events
```

Systems implement `ISimulationSystem` and register for exactly one phase.

Phase ordering is explicit and centralized. Registration order is preserved for multiple systems in the same phase. System registration is sealed once ticking starts so update order cannot change invisibly during a running simulation.

`Infrastructure` is the authoritative pre-production boundary for continuous infrastructure state such as logical power allocation. It runs before Production and Economy so consumers observe current-tick capacity before calculating throughput.

Not every phase contains domain logic yet. The phase model exists now so later gameplay systems can enter the correct execution boundary without creating hidden update-order dependencies.

## Command Boundary

External state changes enter through `ISimulationCommand` values submitted to `SimulationCoordinator`.

A submitted command receives a `SimulationCommandEnvelope` containing:

- the target simulation tick;
- a monotonic submission sequence;
- an optional source identity;
- the command payload/type.

Commands must target a tick that has not executed yet. Commands targeting the same tick execute in submission-sequence order.

The queue executes the current tick's commands during the Input Commands phase before later phases run.

UI, input, network, replay, and automation layers must not bypass this boundary by mutating simulation-owned ECS state directly.

## Simulation State and ECS

`SimulationContext` exposes the simulation-owned `EntityRegistry`, current tick, current phase, deterministic random source, and the opt-in `SimulationJobs` boundary to commands and systems.

The ECS remains responsible for entity/component lifetime and storage. The simulation runtime coordinates when systems and commands are allowed to operate on that state.

Later gameplay systems should prefer stable ECS query ordering wherever gameplay outcomes can depend on iteration order.

## Parallel Simulation Jobs

A `SimulationCoordinator` remains single-threaded unless a `JobScheduler` is supplied during composition.

When a scheduler is present, systems and commands can use `context.Jobs` to schedule bounded work or contiguous `ParallelFor` ranges. Scheduled command work is completed after each command before the next same-tick command executes, and scheduled system work is completed before the next registered system is invoked.

This preserves the existing guarantees:

- phase order remains explicit;
- registration order within a phase remains meaningful;
- same-tick command ordering remains stable even when a command schedules jobs;
- commands cannot leave work running into later phases;
- one system cannot accidentally leave simulation work running into the next system;
- a worker exception is rethrown on the simulation coordinator thread;
- a failed dependency prevents dependent work from executing;
- systems that do not benefit from parallel execution remain unchanged.

Systems may explicitly wait for a handle when a result is needed before `Execute` returns. Worker jobs must not synchronously wait on unfinished work from the same scheduler because that can deadlock a bounded worker pool.

Parallel work must write to independent ranges or use an explicitly controlled merge/reduction step when output ordering matters. Shared simulation RNG access from parallel jobs is not safe merely because the scheduler is available; randomness that affects outcomes must retain a defined request order or use deliberately partitioned deterministic streams.

The coordinator does not own an injected scheduler. The composition root that creates the scheduler is responsible for its shutdown and disposal.

## Random Number Ownership

`SimulationRandom` is owned by `SimulationCoordinator`.

The initial primitive uses a stable SplitMix64 sequence with explicit seed and observable state. The same seed and the same sequence of random requests therefore produce the same values within this runtime implementation.

Simulation code must not use wall-clock-derived seeds or presentation-owned random state for gameplay outcomes.

Future savegame and replay formats should persist the relevant simulation RNG state or reconstruct equivalent streams explicitly.

## Metrics

`SimulationLoopMetrics` currently exposes:

- completed ticks;
- processed commands;
- system invocations;
- pending commands;
- peak pending commands.

These counters are simulation-safe and do not use wall-clock time.

The headless executable may separately measure elapsed host time for diagnostics and benchmark-style throughput reporting. Those measurements do not feed back into simulation decisions.

## Headless Execution

`ForgeLine.Headless` references `ForgeLine.Simulation` directly and starts no graphics, audio, UI, presentation, client, or windowing subsystem.

Example:

```powershell
dotnet run --project src/ForgeLine.Headless/ForgeLine.Headless.csproj --configuration Release -- --ticks 100000 --seed 12345 --tick-rate 20
```

Options:

- `--ticks <count>`: exact maximum number of ticks to run;
- `--seed <value>`: deterministic simulation seed;
- `--tick-rate <hz>`: logical tick rate;
- `--help`: usage information.

Ctrl+C requests graceful cancellation. A normal finite run exits after exactly the requested number of ticks.

## Deterministic-Friendly Contract

The current runtime guarantees deterministic-friendly structure, not universal cross-machine bit-identical simulation.

Required practices are:

- use explicit tick and phase ordering;
- submit external actions through commands;
- preserve stable ordering where outcomes depend on order;
- use simulation-owned seeded randomness;
- avoid wall-clock-dependent game-state mutation;
- avoid rendering-dependent game-state mutation;
- keep headless and interactive simulation execution on the same runtime contracts.

Rollback, replay persistence, savegame persistence, networking, and domain gameplay commands remain outside this runtime foundation and must preserve these contracts when introduced.

## Interactive Execution Owner

Headless execution remains unpaced and calls the coordinator directly. The Windows client instead assigns one dedicated simulation owner thread to the shared runtime.

The client execution owner is responsible for wall-clock pacing only. The coordinator still owns logical ticks, phase ordering, simulation RNG, command ordering, and job-completion boundaries. Wall-clock delay cannot change gameplay decisions.

Platform-authored requests first enter a bounded host queue. Only the simulation owner drains that queue and calls `PlayerCommandGateway`, which then schedules accepted gameplay commands for the normal future tick through `SimulationCoordinator.SubmitCommand`. `SubmitCommand` is therefore not redefined as an arbitrary multi-thread-safe mutation surface.

The interactive catch-up policy executes at most five complete ticks per scheduling pass. Excess wall-clock debt is discarded by resetting the next pacing deadline; logical ticks and already accepted commands are never skipped or partially executed.

Pause/resume is applied between complete ticks through a simulation-owned lifecycle control command. The authoritative match state moves between `Running` and `Paused` without advancing the logical clock. Terminal match snapshots freeze further normal tick advancement while the platform and renderer continue operating.

### Control transitions without gameplay advancement

`SimulationCoordinator.ExecuteControlCommand` exists for host lifecycle controls that must remain simulation-owned but must not execute another normal gameplay tick. It:

- requires an initialized simulation;
- executes the command at the current completed tick in the Input Commands context;
- does not advance `FixedTickClock`;
- does not execute the normal system phase pipeline;
- republishes tick observers so copied presentation state reflects the control transition.

The Windows client uses this path for pause/resume lifecycle transitions and terminal match acknowledgement. Headless full-match execution also uses it to move an authoritative `Ending` result to `Completed` after normal gameplay ticking has stopped. Normal gameplay actions, including surrender, continue to require future-tick scheduling through the command queue.

### Planning pause

The host pauses for several independent reasons. `Planning` is the one that leaves the player in control: the host keeps draining submissions, which schedule commands for the next tick. No tick completes, so copied presentation state would go stale. When planning is the only pause reason, and the player's interaction requests or the number of pending commands changed, the owner calls `SimulationCoordinator.ObserveCompletedTick` for the presentation extractor alone. This advances nothing, records nothing and runs no other observer.

A save may be captured only from a settled pause: `WaitForSettledPause` waits until planning has handed over to the menu and all queued submissions are processed.

### Game speed

Players run a match at 0.5x, 1x, 2x or 4x. Speed changes only how long the host waits between whole ticks. A tick keeps its 50 ms of simulated time, and speed is neither recorded nor saved, so the same commands at the same ticks give the same state at every speed. Every new match starts at 1x.

The client compares completed ticks with real time over each second. When the machine misses the requested speed by more than 10 percent, the HUD shows the achieved speed beside the requested one.

See [Client Execution Ownership](adr/ClientExecutionOwnership.md) for the full ownership and disposal model.
