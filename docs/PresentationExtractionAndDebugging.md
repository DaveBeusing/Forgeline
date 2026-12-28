# Presentation Extraction and Debugging

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

The [serial rendering integration report](rendering/performance-integration/Qualification.md) retains the source-specific correspondence qualification alongside the combined native evidence. For unique unordered current entity IDs, lookup uses the already prepared permutation; duplicate and predecessor semantics remain explicit. Snapshot ownership, player authorization and the producer/consumer publication boundary are unchanged. Native image and counter observations complement the focused correspondence/submission tests; they do not grant human visual acceptance.

<details>
<summary>On this page</summary>

- [Purpose](#purpose)
- [Extraction Timing](#extraction-timing)
- [Snapshot Ownership](#snapshot-ownership)
- [Buffered Handoff](#buffered-handoff)
- [Session and Command Boundaries](#session-and-command-boundaries)
- [Interpolation](#interpolation)
- [Current Test Entity Path](#current-test-entity-path)
- [Generic Instance Renderer](#generic-instance-renderer)
- [Debug Draw](#debug-draw)
- [Simulation-Owned Debug Extraction](#simulation-owned-debug-extraction)
- [Player-facing strategic overlay extraction](#player-facing-strategic-overlay-extraction)
- [Gameplay HUD composition boundary](#gameplay-hud-composition-boundary)
- [Development Overlay](#development-overlay)
- [Performance Instrumentation](#performance-instrumentation)
- [Rendering Baselines](#rendering-baselines)
- [Architecture Guards](#architecture-guards)
- [Faction Intelligence Extraction](#faction-intelligence-extraction)
- [Independent consumers](#independent-consumers)

</details>

## Purpose

The presentation boundary converts mutable simulation/game state into immutable render-facing data. Rendering consumes only extracted snapshots and never queries or mutates live ECS storage.

The canonical flow is:

```text
Simulation / Game State
    ↓
short copy at the end of the tick
    ↓
preparation on a thread of its own
    ↓
PresentationSnapshotBuffer
    ↓
PresentationSnapshot
    ↓
RenderWorld
    ↓
Terrain / Instance / Debug / Overlay Renderers
    ↓
ForgeLine.Graphics
```

This boundary keeps render frequency independent from the fixed simulation rate and preserves headless execution.

## Extraction Timing

`SimulationCoordinator` executes the complete fixed-tick phase order first, including `SnapshotEvents`. Registered `ISimulationTickObserver` instances run only after those phases complete.

`PresentationExtractor` is a presentation-owned observer. Its work has two parts:

1. **Capture** runs inside the tick. It copies the component storage, the combat events of the tick and what the viewing side knows, and it builds the small models that ask live services such as inventories, power or orders.
2. **Preparation** builds the snapshot from this copy: instances, effects, decals, sound, conveyors, sectors, combat groups and alerts. It never reads live simulation state.

A match runs the extractor behind `BackgroundPresentationExtractor`, which prepares on its own thread. Without it, `PresentationExtractor.OnTickCompleted` does both parts at once. Tests, reference scenes and tools use that, so they find the snapshot of a tick right after the tick.

Rules for new content of a snapshot:

- If it only needs components, definitions, terrain or the captured knowledge, it belongs to the preparation.
- If it asks a service that changes during a match, it belongs to the capture and must leave nothing behind that still changes. Keep it short, because the tick waits for it.
- Components may refer to other objects only if those never change. The copy of the storage shares them.

When the preparation falls behind, the waiting frame takes over the newest tick. The ticks between get no snapshot, but their combat events, cargo changes and sounds are kept. `PresentationSnapshotBuffer.SkippedTicks` counts them. The client learns about the end of a match from the capture, so the simulation stops with the right tick even if the picture is still being prepared. See [Pictures prepared beside the tick](adr/PicturesPreparedBesideTheTick.md).

Simulation owns the observer hook but has no dependency on `ForgeLine.Presentation`, `ForgeLine.Graphics`, Direct3D, or the Windows client.

## Snapshot Ownership

`PresentationSnapshot` is complete and immutable. Its instances are stored as small cores in pages, and pages that did not change are shared with the snapshot before. `Changes` lists what is new, changed or removed since that snapshot. Whoever missed one reads the new snapshot in full. See [Small snapshots and their changes](adr/SmallSnapshotsAndTheirChanges.md).

A snapshot contains:

- a unique simulation-session identifier;
- completed simulation tick;
- configured simulation tick duration;
- simulation entity count at extraction time;
- ordered render instances;
- faction-filtered intelligence;
- the local player-experience/HUD read model;
- the latest placement-preview result, identified by request ID and completed tick;
- lightweight construction presentation state;
- copied simulation diagnostics;
- copied world-debug state only while debug capture is enabled.

A `RenderInstance` contains:

- stable `EntityId`;
- copied render transform;
- mesh/resource handle;
- material/pipeline handle;
- presentation visibility flags;
- optional debug identity.

No snapshot stores references into mutable ECS component storage. Mutating simulation state after extraction cannot change an already-published snapshot.

Presentation data is allowed to be lossy, filtered, or aggregated in future systems because it is not authoritative gameplay state.

## Buffered Handoff

`PresentationSnapshotBuffer` is a latest-value handoff. A snapshot can arrive some milliseconds after its tick, so readers must take the tick from the snapshot and not from the simulation.

Publishing uses `Interlocked.Exchange`; readers use `Volatile.Read`. The renderer therefore never blocks the simulation and the simulation never waits for a render consumer.

If rendering is slower than simulation, intermediate snapshots may be skipped. This is intentional: the renderer needs the newest complete presentation state, not every historical frame.

If rendering is faster than simulation, `RenderWorld` retains the previous and current complete snapshots for interpolation.

The latest-value buffer is deliberately **not** used for essential command-result delivery. Accepted/rejected player-command results are published through a separate bounded consumptive `PlayerCommandResultBuffer`. Snapshot replacement can therefore skip intermediate visual/HUD states without silently discarding an unconsumed command result. The command gateway caps total pending plus published results; when the boundary is full, new submissions fail explicitly with `BoundaryFull` rather than growing an unbounded history or overwriting old results.

## Session and Command Boundaries

Every `SimulationCoordinator` allocates a `SimulationSessionId`. All extracted player-facing state and every copied player-command result carry that session identity. A restarted match creates a fresh coordinator and therefore a fresh session ID.

`RenderWorld` never interpolates across different sessions. When it observes a new session, the previous interpolation snapshot is discarded. Selection controllers likewise clear selection, hover state, pending movement requests, and in-progress selection gestures when the session changes. Old entity indices or generations therefore cannot revive a prior-session selection.

Player actions enter simulation through `PlayerCommandGateway`. Each accepted submission records:

- session ID;
- correlation ID;
- command kind;
- command source;
- player-observed completed tick;
- scheduled target tick;
- simulation command sequence.

The gateway retains command objects only on the simulation/host side while they execute. Presentation receives copied `PlayerCommandResultReadModel` values containing the correlation, outcome, rejection details, and resolved tick. Construction commands carry the same correlation through `BuildingCommandProcessingSystem` so authoritative revalidation results are matched to the original player request without polling the mutable command object.

The client now advances simulation on one dedicated simulation owner and renders on one dedicated graphics owner. `SimulationCoordinator.SubmitCommand` is still not treated as generally safe for arbitrary concurrent callers: platform-authored requests first cross a bounded host queue, and only the simulation owner invokes `PlayerCommandGateway`/`SubmitCommand`. The snapshot buffer, presentation-interaction state, and result buffer remain the synchronized handoff primitives between owners.

## Interpolation

The default simulation target is 20 Hz, or 50 ms per tick. Rendering can run independently at a much higher rate.

The client maintains a real-time accumulator and derives:

```text
alpha = accumulated render time / simulation tick duration
```

clamped to 0..1.

`RenderWorld` matches entities across the previous/current snapshots by stable `EntityId` and interpolates position, rotation, and scale. New entities without a previous state use the current transform directly.

Interpolated transforms are presentation-only. They never feed back into simulation state, command processing, collision, combat, or save/replay state.

## Current Test Entity Path

`ForgeLine.Game` provides the simulation-side state used by the current interactive movement path:

- `WorldTransform`;
- `MovementOrder`;
- `GroundMovement`;
- `GroundMovementState`;
- `GroundMovementSystem`;
- `VisualIdentity`.

`VisualIdentity` contains a stable numeric visual identifier and visibility flags only. It contains no GPU resources, graphics objects, pipelines, shaders, or presentation references.

The Windows client creates a configurable grid of controllable ground entities. Accepted movement commands are consumed by authoritative fixed-tick locomotion while the renderer displays smoothly interpolated extracted transforms. `LinearVelocity` and `LinearMotionSystem` remain narrow low-level fixtures for validating fixed-tick transform integration independently of RTS locomotion.

Use:

```powershell
dotnet run --project src/ForgeLine.Client/ForgeLine.Client.csproj --configuration Release -- --render-stress 1000
```

to create a 1,000-instance development stress scene.

## Generic Instance Renderer

`SimpleInstanceRenderer` renders copied instances using compiled mesh and material bindings. It handles interpolation, spatial queries, LOD, batching and submission diagnostics. Units and buildings use their authored assets; mechanical parts and infantry skinning have dedicated paths.

Large eligible views use [GPU object selection](adr/ObjectsChosenByTheGraphicsCard.md) and [occlusion](adr/ObjectsHiddenByOthers.md). Matches use [streamed texture and mesh detail](adr/DetailAsNeeded.md); captures retain deterministic CPU selection and full-detail loading. See [scalable rendering](ScalableRendering.md) and the [feature inventory](RendererFeatureInventory.md) for conditions and limits.

## Debug Draw

`DebugDraw` is presentation-only and supports:

- lines;
- axis-aligned boxes;
- circles/ranges;
- point markers;
- labels.

When disabled, primitive methods return before collecting geometry. Regression coverage verifies that repeated disabled primitive submission does not allocate on the calling thread.

`DebugDrawRenderer` uses a bounded reusable upload buffer and a line-list graphics pipeline. World labels reuse the development overlay text renderer after projection through the RTS camera.

The Windows client uses:

- **Shift + F1** — toggle the development metrics overlay;
- **F2** — toggle world debug visualization, including terrain chunk debug state, entity bounds, ground-movement velocity vectors, targets, and local steering neighborhoods.

## Simulation-Owned Debug Extraction

F2 remains a presentation request, but the client no longer polls mutable gameplay-system debug state during rendering. `PresentationInteractionState` publishes whether debug data is requested and the current presentation-plane height. At the completed-tick observer boundary, `PresentationExtractor` enables the existing opt-in diagnostic capture and copies the resulting movement, formation, navigation, spatial, construction, extraction, logistics, supply, combat, artillery, readiness, intelligence, opponent, and strategic-infrastructure read models into the same session/tick envelope.

Disabled debug capture publishes `Debug = null` and avoids constructing that heavyweight aggregate. Construction state remains available independently when active because the normal placement/construction feedback needs it even with F2 off.

Because the debug request is consumed at a completed-tick boundary, changing F2 can take one simulation tick before all underlying opt-in systems reflect the new capture state. Debug data is observational and never feeds simulation decisions.

## Player-facing strategic overlay extraction

Strategic overlays use a dedicated `StrategicOverlaySnapshot` published with the normal presentation snapshot. Extraction is mode-aware and copies stable player-facing Logistics, Supply, Sensors, Navigation, and Power read models at the completed-tick boundary.

This contract is intentionally separate from `PresentationDebugSnapshot`. Enabling a strategic overlay does not require enabling developer diagnostics, and the overlay renderer does not treat arbitrary debug data as gameplay authority. Owned entity/component state is copied by the extractor; battlefield intelligence remains faction-filtered before presentation.

The Power overlay copies logical `PowerNetworkId` membership plus generator/consumer operating state and network aggregates. Because no physical transmission topology exists in the authoritative model, the player-facing contract contains no fabricated power-link collection and the renderer draws no power lines.

`All` combines overlay families with bounded visualization counts and ordering rather than attempting to render every diagnostic primitive.

## Gameplay HUD composition boundary

The Windows render host has one explicit production HUD path: `GameplayHudRenderer`. It composes small RTS-specific `IGameplayHudSurface` implementations and supplies one `GameplayHudRenderContext` containing the current immutable snapshot, camera, world bounds, information-layer view, action/targeting views, DPI-aware `GameplayHudLayout`, and player-facing world overlay.

The layout defines stable safe-area regions rather than allowing each feature to derive unrelated viewport-relative coordinates. Current named regions are the top status bar, selection inspector, action dock, alert stack, minimap, and optional secondary view. Layout scale starts from the existing 96-DPI baseline and combines it with the configured UI scale.

The production HUD and development diagnostics have separate owners. Turning development metrics off does not disable gameplay HUD state. The live composition includes the resource/power strip, notifications, minimap, guidance, group overview, Operations and the existing action rings. Selection details use the shared read-only status/tooltip path; rectangular dock, mode-bar and selection-inspector regions are retired. Controllers consume immutable player/action/selection snapshots and submit through validated requests rather than reading live ECS or treating UI activation as success. See [current HUD composition and input parity](HudSurfaceConsolidation.md) and [Graphical battlefield HUD](GraphicalBattlefieldHud.md). Match results, pause, help and onboarding retain their production-owned paths; engineering overlays remain diagnostic.

## Development Overlay

The development overlay is intentionally lightweight and uses a small built-in glyph renderer rather than a production UI/text stack.

It exposes at minimum:

- FPS;
- frame time;
- CPU render time;
- simulation tick;
- last measured simulation tick time;
- simulation entity count;
- visible / total terrain chunks;
- draw/submission count;
- rendered / total extracted instances;
- aggregate job execution time when a scheduler is present;
- total allocated bytes;
- managed heap size;
- Gen 0 / Gen 1 / Gen 2 collection counts.

Metrics may be one frame or one diagnostic-sampling interval behind the active frame. They are diagnostic observations only and never affect simulation behavior.

## Performance Instrumentation

`FrameTimingTracker` records smoothed frame and CPU-render durations.

`PresentationSnapshotBuffer` reports the time that the latest snapshot took inside the tick, beside it and for the hand over. The report about slow frames contains all three.

Terrain and generic instance renderers expose deterministic submission/culling counters. Debug rendering exposes line and draw-call counts.

GPU timestamp queries are deferred. The current graphics abstraction does not yet expose a clean timestamp-query lifecycle, readback ownership, or frequency conversion contract. GPU timing should be added only when that abstraction can be introduced without leaking D3D12-specific synchronization details into presentation code.

## Rendering Baselines

The rendering BenchmarkDotNet host includes:

- terrain mesh generation;
- visible terrain chunk submission;
- 1,000 near-field simple render instances;
- 5,000 total simple instances with a 4,000-instance far field intended to exercise frustum culling.

Run:

```powershell
dotnet run --project benchmarks/ForgeLine.Rendering.Benchmarks/ForgeLine.Rendering.Benchmarks.csproj --configuration Release
```

Benchmark timing is non-binding and hardware-dependent. Keep BenchmarkDotNet environment metadata with captured results and compare like-for-like runs.

CI compiles these benchmarks but does not enforce FPS or timing thresholds.

The Windows client smoke path can additionally exercise 1,000 extracted instances:

```powershell
dotnet run --project src/ForgeLine.Client/ForgeLine.Client.csproj --configuration Release --no-build -- --smoke-test --render-stress 1000
```

This is a stability/submission smoke workload, not a performance pass/fail threshold.

## Architecture Guards

`build/Validate-ProjectReferences.ps1` rejects graphics, presentation, UI, client, Windows platform, audio, and editor dependencies reachable from `ForgeLine.Simulation`.

It also rejects graphics/audio/UI/presentation/client/Windows dependencies from `ForgeLine.Headless`.

These checks preserve the invariant that a complete simulation remains runnable without presentation or graphics initialization.

Ground-movement debug capture is opt-in and copies immutable diagnostic values at simulation tick boundaries. Presentation never retains live ECS movement references. See [Ground Movement and Local Steering](GroundMovementAndSteering.md).

## Faction Intelligence Extraction

When a presentation composition provides a `FactionIntelligenceStore` and viewing faction, `PresentationExtractor` applies the authoritative battlefield-intelligence result before publishing render instances. Enemy entities carrying `IntelligenceSignature` are included only while currently identified for that faction. Detected-only radar contacts remain separate contact read models.

A bounded `FactionIntelligenceSnapshot` can carry explicit Unexplored, Explored, and Visible cells plus Detected/Identified last-known contacts. F2 debug visualization can render those cells, sensor ranges, contact markers, and sensor timing without mutating simulation visibility.

See `BattlefieldIntelligence.md` for the authoritative sensing and targeting semantics.

## Independent consumers

The platform/input owner and render owner each maintain their own `RenderWorld` over the same immutable latest-value snapshot buffer. They never share mutable interpolation state.

Rendering calculates interpolation from elapsed host time since the newest completed snapshot it observed. If simulation is late, rendering may repeat/interpolate the existing complete snapshot; it never asks simulation to execute a tick.

Platform-side picking intentionally operates against the latest complete presentation state rather than live ECS. Camera state sent to rendering uses copied `RtsCameraState`. World-debug lines/labels and action/tactical panel views are copied per render request so their mutable controller/build state remains owned by the platform thread.

Render-frame requests are latest-value work and may supersede older visual requests. Essential gameplay command results remain in `PlayerCommandResultBuffer` and are not lost by visual replacement.
