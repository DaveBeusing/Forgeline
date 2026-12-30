# Hierarchical Navigation

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

<details>
<summary>On this page</summary>

- [Purpose](#purpose)
- [Ownership and Dependencies](#ownership-and-dependencies)
- [Movement Classes](#movement-classes)
- [Traversability Grid](#traversability-grid)
  - [Posts](#posts)
- [Sectors and Portals](#sectors-and-portals)
- [High-Level Search](#high-level-search)
- [Local Refinement](#local-refinement)
- [Request and Result Lifecycle](#request-and-result-lifecycle)
- [Cancellation and Stale Results](#cancellation-and-stale-results)
- [Versioning and Invalidation](#versioning-and-invalidation)
- [Failure Behavior](#failure-behavior)
- [Diagnostics](#diagnostics)
- [Central Divide operational qualification](#central-divide-operational-qualification)
- [Validation](#validation)
- [Benchmarks](#benchmarks)
- [Current Limitations](#current-limitations)
- [Bounded refinement recovery](#bounded-refinement-recovery)
- [Executed refinement measurements](#executed-refinement-measurements)

</details>

## Purpose

ForgeLine uses hierarchical navigation so long-distance RTS movement scales with regional structure instead of running one full-resolution global A* search for every unit.

The implemented ground-navigation stack is:

```text
Sector graph
    ↓
High-level route
    ↓
Local traversability grid
    ↓
Sector corridor
    ↓
Refined local route
    ↓
Ground movement waypoints
```

Ground locomotion remains separate. Navigation decides where a ground unit should travel; `GroundMovementSystem` owns final fixed-tick movement, terrain following, separation, short-range obstacle steering, arrival, and transform mutation.

## Ownership and Dependencies

`ForgeLine.Navigation` owns derived navigation data and pathfinding algorithms. It depends only on lower-level Core, Jobs, and World projects.

`ForgeLine.Game` owns the ECS-facing path-request lifecycle through `HierarchicalNavigationSystem`. The simulation coordinator provides the canonical `NavigationRequests` phase before `Movement`.

Presentation may visualize navigation read data. It does not write navigation or simulation state.

## Movement Classes

The baseline ground movement classes are:

- `Infantry`
- `Wheeled`
- `Tracked`

Each resolves to `NavigationCapabilities`, currently defining maximum traversable slope and slope cost weighting. Capabilities are part of the high-level cache key so routes derived for different mobility constraints cannot be mixed.

Rail-specific movement, road bonuses, air/naval navigation, and faction-specific navigation rules are deferred.

## Traversability Grid

`NavigationGridBuilder` derives an immutable grid from:

- canonical terrain height and surface normals;
- configured navigation cell size;
- static obstacle bounds;
- obstacle clearance.

A [barrier wall](BuildingPlacementAndConstruction.md#walls-and-routes) blocks no cell. It closes the border between two cells, and every search asks `NavigationGrid.CanCross` before it steps across. A diagonal step needs all four borders around its corner. [Tank traps and wire](BuildingPlacementAndConstruction.md#wire-tank-traps-and-mines) lie on such borders too. Traps close them for vehicles only, and wire makes the step more expensive for infantry and wheels.

The default cell size is 8 m and must divide the world chunk size exactly. Each cell records sampled height, slope, terrain presence, and static blockage.

Traversability is evaluated per movement capability. Slope contributes a movement cost until the capability limit is exceeded.

### Posts

The feet of conveyors are far narrower than a path cell. From a cell size of 8 m on, `NavigationPosts` keeps their cells open instead of blocking them:

- Paths use a point beside the feet instead of the cell centre. It is at least 5 m away from every foot. If no such point exists, the cell is blocked.
- A step between two cells is closed when the way between their points comes closer than 5 m to a foot. A gap of 16 m is therefore open, and a row of feet 8 m apart is closed, because a tank does not fit through it.
- The simplified path keeps every cell with a moved point, so that no shortcut runs into a foot.
- The search for wheeled logistics vehicles measures its distance to a foot from the way itself.

Smaller cells show the gaps themselves and still block the cell of a foot. Maps without conveyors get exactly the same grid as before.

A rebuild of a 128 × 128 grid took 7 ms without feet, 15 ms with 100 and 56 ms with 2,000 (Linux container, best of five). It happens when feet are built or removed.

## Sectors and Portals

The local grid is divided into fixed-size navigation sectors aligned to chunk structure. Sector size must divide the number of navigation cells per chunk.

Adjacent sectors are connected only where their shared boundary contains traversable cells for the selected movement class. Each contiguous traversable boundary run creates one representative portal at its midpoint.

The resulting high-level graph is compact relative to the local grid and contains no presentation dependency.

## High-Level Search

Long routes use A* over the sector graph.

A full high-resolution world search is not the primary architecture. The high-level result contains ordered sectors, transition portals, and the expanded high-level node count.

Sector-route results are cached by navigation version, complete movement capabilities, start sector, and destination sector. Units or future combat groups sharing a movement class and regional endpoints therefore reuse the same high-level route computation.

## Local Refinement

After high-level routing, local A* first refines the route inside the selected sector corridor.

The first pass permits only sectors in the high-level route. If that exact corridor cannot refine successfully, a one-sector expansion is attempted. Only after both fail does the explicit node-budgeted general search below run; budget exhaustion is reported separately.

Eight-directional movement is supported with diagonal corner-cut prevention. The final cell path is simplified at direction changes and converted into world-space waypoints for ground locomotion.

## Request and Result Lifecycle

Player input still enters through `MoveEntitiesCommand`.

For entities with `NavigationAgent`, `HierarchicalNavigationSystem` performs the following in the `NavigationRequests` phase:

1. Capture the accepted movement order and remove it from direct locomotion.
2. Create a versioned `NavigationPathRequest`.
3. Schedule read-only pathfinding through the simulation job scheduler when available.
4. Complete work at the normal simulation job boundary.
5. Apply completed results only on a later `NavigationRequests` boundary.
6. Reject results whose requester, request ID, order, or navigation version is stale.
7. Publish one local waypoint at a time as a normal `MovementOrder`.
8. Allow `GroundMovementSystem` to consume and complete that local order.
9. Publish the next waypoint on a later navigation phase until the route is complete.

Path jobs never mutate transforms or ECS state.

Workers finish in any order, and a match may not depend on it. The simulation therefore settles the end points and the place in the route cache of every search before a worker gets it (`HierarchicalPathfinder.Prepare`), and takes the finished routes in the order of their requests (`CompletedPaths`).

If no scheduler is configured, the same result queue is used and results still enter through the navigation phase boundary.

## Cancellation and Stale Results

A newer movement order supersedes an older pending request. The old ECS pending marker is canceled immediately. A worker already computing that immutable request may finish, but its result is discarded by request ID and order checks.

Replacing the navigation world also invalidates old requests and routes through `NavigationVersion`.

This avoids unsafe worker-side ECS mutation while ensuring obsolete results cannot take ownership of live movement.

## Versioning and Invalidation

`NavigationVersionTracker` provides a monotonic invalidation hook for future world changes.

A `NavigationWorld` is immutable for one version. When traversability-relevant world state changes, build a replacement derived navigation world with a new version and pass it to `HierarchicalNavigationSystem.UpdateWorld`.

Updating the world clears high-level route cache entries, causes active routes to be re-requested, and rejects pending results from the old version.

Localized incremental rebuilds are deferred until measurements justify the added complexity.

## Failure Behavior

Path search returns explicit failure states:

- start outside navigation world;
- destination outside navigation world;
- start blocked;
- destination blocked;
- no high-level route;
- no local refined route;
- stale navigation version;
- canceled request.

Game integration records route failures in `NavigationFailureState` instead of inventing direct fallback movement through blocked terrain.

## Diagnostics

`NavigationPath.Diagnostics` records high-level expanded nodes, local expanded nodes, refined cell count, route length, and high-level cache hits.

`HierarchicalNavigationSystem.LastDiagnostics` additionally records cumulative queued, completed, failed, canceled, and stale requests, current pending and active routes, and latest latency.

F2 development visualization can show local traversable and blocked cells, nearby sector boundaries, sector portals, the latest high-level portal route, and the latest refined waypoint route.

## Central Divide operational qualification

The canonical Central Divide map is qualified through the same `NavigationWorld` and `HierarchicalPathfinder` used by gameplay.

Map qualification checks:

- both starts to every strategic site for Tracked movement;
- both starts to every strategic site for Wheeled movement;
- both starts to every contested resource for Tracked movement;
- direct opposing-start connectivity;
- an opposing-start route after disabling North Bridge;
- an opposing-start route after disabling South Ford.

Each single-crossing-loss case rebuilds navigation from the map's authoritative obstacle contract. No unrestricted full-map fallback or map-specific movement shortcut is permitted.

`CentralDividePathfindingBenchmarks` measures cross-map, expansion, and bridge-loss alternate-route workloads against the complete canonical terrain.

## Validation

Correctness fixtures cover open fields, movement-class slope constraints, static obstacles, blocked boundaries, choke points, multi-sector routes, explicit unreachable destinations, high-level cache reuse, job-scheduled simulation handoff, stale-result rejection, and large-map hierarchy scaling.

The large-map test requires local expansion to remain below the complete high-resolution grid cell count for a distant route. This protects the architectural property without introducing a hardware-sensitive timing assertion.

## Benchmarks

`ForgeLine.Navigation.Benchmarks` contains a multi-chunk long-distance route workload. `FortificationBenchmarks` measures the rebuild and the route check for [field defences](BuildingPlacementAndConstruction.md#limits-and-cost).

Run:

```powershell
dotnet run --project benchmarks/ForgeLine.Navigation.Benchmarks/ForgeLine.Navigation.Benchmarks.csproj --configuration Release
```

Benchmark timing is evidence for optimization work and is not a CI pass/fail gate.

## Current Limitations

The current implementation intentionally excludes formation slot placement, formation-specific local avoidance, road and rail movement bonuses, air/naval navigation, tactical combat routing, advanced dynamic replanning, flow fields, and localized incremental navigation-grid rebuilds.

These should be added only when gameplay requirements and measurements justify the permanent complexity.

## Bounded refinement recovery

The existing cached high-level route and local expansion-0/expansion-1 searches remain the normal path. If both corridors fail, a general local search uses the same immutable grid, movement capabilities, slope costs, deterministic frontier and diagonal clearance. Its additional expansion budget defaults to 16,384 nodes per request (`maximumFallbackExpandedNodes` on HierarchicalPathfinder). It does not become the primary long-range strategy or an unbounded per-unit/tick search. The constructor rejects non-positive budgets.

Successful paths include all local expansions in ExpandedLocalNodes. The cached coarse sectors/portals describe the initial plan; refined cells and waypoints describe the actual detour. Existing movement groups continue sharing one route.

- `NoHighLevelRoute`: no connection in the coarse graph.
- `NoLocalRoute`: both corridors failed and the bounded general frontier was completely exhausted, proving local disconnection in the current topology.
- `SearchBudgetExhausted` (appended value 9): the general frontier still had unexplored work at the budget boundary. This is an incomplete request, not proof of unreachable terrain; the existing command owner retains its explicit failure reason and controls retry/replacement. No automatic unbounded continuation is scheduled.

The 64×64-cell regression from issue #327 succeeds for Infantry, Wheeled and Tracked. Additional cases cover a false different-sector coarse corridor, true disconnection, budget exhaustion, unaffected fast-path success with a one-node fallback budget, repeatable paths and 72 small seeded maps compared against a test-only reference reachability search, including every simplified segment's diagonal clearance. Endpoint projection and existing movement-quality gates remain unchanged.

NavigationPath and serialized component layouts remain unchanged. The new failure value uses the existing enum field; no new authoritative command/component or save envelope is introduced. Existing schema 6 is retained.

## Executed refinement measurements

[Portable raw reports and source hashes](NavigationRefinementMeasurements.json) retain the sequential candidate-then-master BenchmarkDotNet ShortRun pair: identical normal long-distance and issue-#327 workloads, three warmups and three measured iterations, in-process, Windows 11 / Core Ultra 9 285HX / SDK 10.0.402 / runtime 10.0.13. Current-master navigation files are the baseline; the candidate navigation is from d2f1365b. Both working-tree builds carry 0.1.464-dev metadata; source SHA256s identify the actual methods rather than pretending these are clean final-head binaries.

| Workload | Master mean / bytes per operation | Candidate mean / bytes per operation |
| --- | --- | --- |
| Normal long-distance success | 1747.210 us / 327848 | 1106.776 us / 327848 |
| Out-of-corridor detour | 115.777 us / 36440, false NoLocalRoute | 135.916 us / 69721, valid route |

The added successful search costs 33281 measured managed bytes in this small counterexample. The normal workload allocates exactly the same number of bytes. With three measurements, wide confidence intervals and an unisolated host, the timing difference is descriptive and establishes no normal-path speedup, whole-world performance guarantee or frame/tick-rate acceptance. The old detour result performs less work because it incorrectly rejects the route.
