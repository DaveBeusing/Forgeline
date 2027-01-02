# Gameplay Telemetry and Match Analysis

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

<details>
<summary>On this page</summary>

- [Purpose](#purpose)
- [Architecture Boundary](#architecture-boundary)
- [Reproducibility](#reproducibility)
- [Stable Metric Contract](#stable-metric-contract)
  - [Economy and Production](#economy-and-production)
  - [Power](#power)
  - [Logistics and Supply](#logistics-and-supply)
  - [Units, Combat, Expansion, and Match Result](#units-combat-expansion-and-match-result)
- [Progression Milestones](#progression-milestones)
- [Debug Summaries](#debug-summaries)
- [Headless Batch Execution](#headless-batch-execution)
- [Aggregation](#aggregation)
- [Revision Comparison](#revision-comparison)
- [Validation](#validation)
- [Normal-profile pacing outcomes](#normal-profile-pacing-outcomes)
- [Bounded player after-action report](#bounded-player-after-action-report)
- [Decision benchmark extension](#decision-benchmark-extension)
- [Deposits over time](#deposits-over-time)

</details>

## Purpose

FORGELINE gameplay telemetry provides reproducible evidence for pacing, economy, logistics, combat, progression, and match-result analysis.

It is deliberately observational. Telemetry does not submit simulation commands, own authoritative gameplay state, alter priorities, grant resources, move units, select targets, or affect match results.

## Architecture Boundary

Gameplay telemetry is separate from engine and renderer performance diagnostics.

- GameplayTelemetryCollector reads completed simulation state and existing subsystem metrics.
- The collector is advanced by the headless host after each completed simulation tick.
- GameplayTelemetrySnapshot is a read-only structured result for one match.
- GameplayTelemetryAnalysis aggregates multiple fresh-match snapshots and compares compatible aggregate series.
- GameplayTelemetryBatchReport owns JSON serialization in the headless host.
- --diagnostics-output remains the engine/runtime diagnostics path.
- --telemetry-output is the gameplay/balance evidence path.

The simulation remains independent from the headless report format. No telemetry type participates in gameplay authority or command processing. Hot-path collection reuses scratch storage where practical, and enabling gameplay telemetry does not enable the heavier existing debug-capture paths.

## Reproducibility

Every telemetry match records its deterministic simulation seed.

For a headless batch, match seeds are derived from the configured starting seed:

    match 1 = starting seed
    match 2 = starting seed + 1
    match 3 = starting seed + 2
    ...

Each match is created as a fresh vertical-slice runtime. State, scratch storage, diagnostics, and telemetry do not carry between matches.

Reproducible evidence requires the same repository revision, scenario profile, starting seed, match count, tick budget, and gameplay configuration.

Runtime and machine metadata are retained in the batch report for context, but gameplay metric values are based on logical simulation state rather than wall-clock timing.

## Stable Metric Contract

Telemetry schema version 2 uses stable metric names together with an explicit owner, dimension, numeric value, and unit.

Owner values use:

- match for match-wide measurements;
- player:<id> for participant-owned measurements;
- network:<id> only when a power network cannot be associated with a configured participant.

Dimensions use stable resource or unit keys where a metric has a content dimension. Empty dimension means the metric is already fully identified by its name and owner.

### Economy and Production

| Metric | Meaning | Unit |
|---|---|---|
| economy.resource_income.quantity | Extracted raw-resource quantity observed from deposit depletion | quantity |
| economy.processing.output.quantity | Cumulative processing output | quantity |
| economy.processing.throughput_per_second | Processing output divided by logical observed seconds | quantity_per_second |
| economy.production.utilization | Running processing-facility ticks divided by observed facility ticks | ratio |
| storage.utilization.average | Average aggregate owned storage utilization | ratio |
| storage.utilization.peak | Peak aggregate owned storage utilization | ratio |

Resource-income dimensions use stable resource keys such as resource.ferrous_ore.

### Power

| Metric | Meaning | Unit |
|---|---|---|
| power.generation.average | Average generation over observed ticks | power |
| power.demand.average | Average demand over observed ticks | power |
| power.shortage.duration_seconds | Logical duration with power deficit | seconds |

Power shortage is observed from real network deficit. It does not infer shortage from later production state.

### Logistics and Supply

| Metric | Meaning | Unit |
|---|---|---|
| logistics.cargo.delivered.quantity | Physical Cargo Transport delivered quantity | quantity |
| logistics.cargo.completed_orders | Completed cargo orders | count |
| logistics.cargo.route_failures | Cargo route failures | count |
| logistics.cargo.failed_transports | Failed cargo transports in the final observed state | count |
| logistics.cargo.travel_time.average_ticks | Average completed cargo-order elapsed ticks | ticks |
| logistics.cargo.travel_time.maximum_ticks | Maximum completed cargo-order elapsed ticks | ticks |
| logistics.distribution.completed_requests | Completed automated distribution requests | count |
| logistics.distribution.failed_requests | Failed automated distribution requests | count |
| supply.fuel.transferred.quantity | Physical Fuel transferred through battlefield supply | quantity |
| supply.ammunition.transferred.quantity | Physical Ammunition transferred through battlefield supply | quantity |
| supply.shortage.duration_seconds | Match time with at least one Low/Critical/Unsupplied unit | seconds |

Cargo travel starts at the authoritative order submission tick and completes when the order leaves the transport after normal completion.

### Units, Combat, Expansion, and Match Result

| Metric | Meaning | Unit |
|---|---|---|
| units.production.completed | New owned unit entities observed after telemetry start | count |
| units.losses | Previously observed owned units no longer present | count |
| combat.damage.applied | Cumulative authoritative combat damage | health |
| combat.destructions | Cumulative authoritative combat destructions | count |
| expansion.completed_buildings | Buildings completed after telemetry start | count |
| match.duration.ticks | Authoritative completed tick or current tick | ticks |
| match.duration.seconds | Logical match duration | seconds |
| match.terminal | 1 when the lifecycle is completed, otherwise 0 | boolean |
| match.winner | Winning player ID, or 0 when no winner exists | player_id |

Unit dimensions use stable unit keys such as unit.directorate.main_battle_tank.

In addition to numeric match metrics, every snapshot contains a structured match-result block with public match status, lifecycle phase, outcome, termination reason, winner, defeated participant, start/completion/finalization ticks, and lifecycle transition count.

## Progression Milestones

The retained milestone list records the first observed tick for:

- progression.first_extractor_expansion;
- progression.first_supply_depot_expansion;
- progression.first_scout_produced;
- progression.first_main_battle_tank_produced;
- progression.first_artillery_produced;
- progression.first_offensive_commitment.

Milestones are participant-owned and recorded once per match.

## Debug Summaries

Each telemetry snapshot includes compact end-of-match summaries for:

- supply state and transferred Fuel/Ammunition;
- processing and unit-production activity;
- each participant's surviving combat-unit count and centroid as a coarse front indicator;
- each computer-controlled participant's current strategic state and active objective.

These summaries are diagnostic observations only. They do not create hidden gameplay knowledge or alter opponent decisions.

## Headless Batch Execution

Create a five-match deterministic validation batch:

    dotnet run --project src/ForgeLine.Headless/ForgeLine.Headless.csproj --configuration Release -- --scenario central-divide --profile validation --ticks 80000 --seed 2026 --matches 5 --require-terminal --telemetry-output artifacts/balance-telemetry.json

Diagnostics and gameplay telemetry can be emitted together:

    dotnet run --project src/ForgeLine.Headless/ForgeLine.Headless.csproj --configuration Release -- --scenario central-divide --profile validation --ticks 80000 --seed 2026 --matches 5 --require-terminal --diagnostics-output artifacts/match-soak.json --telemetry-output artifacts/match-soak.telemetry.json

The repository helper does this by default:

    pwsh ./build/Run-MatchSoak.ps1 -Profile validation -Matches 5 -TicksPerMatch 80000 -Seed 2026

## Aggregation

The batch report aggregates every compatible metric series by stable name, owner, dimension, and unit.

For each series it records sample count, minimum, maximum, mean, and population standard deviation.

Progression milestones are aggregated separately with sample count, minimum tick, maximum tick, and mean tick.

A missing milestone is not converted into tick zero. The milestone sample count therefore communicates how many matches actually reached the event.

## Revision Comparison

Compare a new batch against a previously retained telemetry report:

    dotnet run --project src/ForgeLine.Headless/ForgeLine.Headless.csproj --configuration Release -- --scenario central-divide --profile validation --ticks 80000 --seed 2026 --matches 5 --require-terminal --telemetry-output artifacts/current.json --telemetry-baseline artifacts/baseline.json

Comparison is performed only for metric series present in both reports with the same name, owner, dimension, and unit.

Each comparison records baseline mean, current mean, absolute delta, and relative delta when the baseline mean is non-zero.

A comparison is evidence, not an automatic balance decision. Interpretation still requires gameplay context and controlled changes.

## Validation

Gameplay telemetry coverage includes:

- observational-only state invariants;
- resource-income cross-check against authoritative extraction totals;
- deterministic-seed reproducibility;
- JSON serialization round-trip;
- batch aggregation and comparison;
- long-run finite/non-negative metric validation.

The canonical CI terminal match emits both engine diagnostics and gameplay telemetry. The manually dispatched Match Soak workflow emits both reports for multi-match analysis.

## Normal-profile pacing outcomes

Schema 2 adds a bounded Pacing array with explicit nullable ticks for each
configured participant: first conveyor delivery into a building, committed
processing output, actual mobile field supply, completed paid research, current
faction-authorized contact, observed chain blockage/recovery and a completed
building outside that participant's authored start build area. First damage is a
separate match-wide observation, not a scouting fact. Missing events serialize
as null, never tick zero. Aggregate Pacing retains reached/unreached match counts
and nullable minimum/maximum/mean ticks. Existing metric names remain unchanged;
schema-1 baselines are rejected rather than compared as if they had this contract.

The completed-action journal retains both latest and first observations. A late
collector can recover the exact recorded event tick for these journal events;
contact, combat and expansion record their first collector observation. Collect
once after every completed tick for complete timing. No enemy inventory is read
to confirm a local guidance achievement.

Batch reports include the build's informational source identity. Headless match
participants are computer-controlled; an isolated command-driven opening with two
human slots is separate evidence. Opponent detail assessments are optional: the
match report exposes StrategyAssessmentAvailable=false when detailed diagnostic
capture is disabled. Default numeric detail fields then provide no economy or
force assessment. This avoids a previous Single() crash in telemetry-only runs.

Normal Gameplay measurements use Standard starting stock and the unchanged
Gameplay opponent/configuration values. Validation retains its separate stock,
parameters and terminal gate. Neither profile's success substitutes for the other.

## Bounded player after-action report

The [match-flow guide](MatchFlowAndPlayerExperience.md) and [strategic debrief](AfterActionStrategicDebrief.md) describe the player-scoped first/latest summary, authority and unavailable-history behavior.

## Decision benchmark extension

Headless telemetry output can also retain bounded decision observations and a schema-1 pacing benchmark block with nullable availability, cohort-safe comparisons and advisory thresholds. Existing client telemetry does not enable this extension. See [Match pacing benchmarks](MatchPacingBenchmarks.md).

## Deposits over time

`DepositHistoryObserver` records how long the deposits of a match last. Headless telemetry adds its result to every match as `Deposits`; the client does not use it. It only reads finished ticks, and a test compares the checksum of a match with and without it.

| Part | Content |
|---|---|
| `Deposits` | For every deposit of the map: the first tick with extraction, the tick when half is left, the tick when it is empty, the time with an extractor, the time it worked, and how long it stood still by side and [reason](ResourceDepositsAndExtraction.md#extractor-association). An empty deposit does not count as standing still. |
| `Flow` | For every minute, side and resource: income, consumption and stock. The stock counts all finished buildings and trucks of the side. Consumption is what left the stock, so it also contains losses. |
| `Shortages` | For every side and raw resource: the first tick of a shortage and the time of all shortages. A shortage is at least one minute in which a plant waits for a resource and the side has less than one batch of it anywhere. A truck that is late is no shortage. |

`dotnet run --project benchmarks/ForgeLine.Simulation.Benchmarks --configuration Release -- --deposit-matches generated:4 1 4` plays four matches between equal opponents on Hard and writes one line of JSON per match. The values are the map, the first seed, the number of matches and, if wanted, the longest match in ticks. A map is a registered key such as `place.cologne.v2`, or `generated:` with the width in kilometers for a map with resource fields. [How long deposits last](ResourceDepositsAndExtraction.md#how-long-deposits-last) shows the results.
