# Resource Deposits and Extraction

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

<details>
<summary>On this page</summary>

- [Purpose](#purpose)
- [Resource definitions](#resource-definitions)
- [Amounts and fields](#amounts-and-fields)
- [Deposit state](#deposit-state)
- [Extractor association](#extractor-association)
- [Fixed-tick extraction](#fixed-tick-extraction)
- [How long deposits last](#how-long-deposits-last)
- [Time until a deposit is empty](#time-until-a-deposit-is-empty)
- [Ownership and eligibility](#ownership-and-eligibility)
- [Output handoff](#output-handoff)
- [Power integration](#power-integration)
- [Diagnostics and read models](#diagnostics-and-read-models)
- [Headless validation](#headless-validation)
- [Benchmarks](#benchmarks)
- [Architectural boundaries](#architectural-boundaries)
- [Vertical Slice resource presentation](#vertical-slice-resource-presentation)

</details>

## Purpose

FORGELINE models raw resources as finite physical deposits in the simulation world. Extraction is authoritative fixed-tick simulation state and remains independent of rendering, UI, storage, transport, processing, and market systems.

The initial vertical-slice resource IDs are:

- `1` — `resource.ferrous_ore` — Ferrous Ore
- `2` — `resource.volatiles` — Volatiles
- `3` — `resource.silicates` — Silicates
- `4` — `resource.steel` — Steel
- `5` — `resource.fuel` — Fuel
- `6` — `resource.electronics` — Electronics

Only Ferrous Ore, Volatiles, and Silicates are extractable in the initial slice. Steel, Fuel, and Electronics are stable catalog resources produced through industrial recipes. Deposits of Rare Elements (`8`) lie in the contested part of a map.

## Resource definitions

`ResourceId` is a stable numeric gameplay identifier. Human-readable keys and metadata live in `ResourceDefinition` and `ResourceCatalog`.

`InitialResourceDefinitions.CreateCatalog()` provides the initial vertical-slice definitions. Simulation code compares stable IDs and does not branch on display strings or CLR type names.

Each definition exposes:

- stable resource ID;
- canonical data key;
- display name;
- default extraction rate, where zero marks a non-extractable processed resource;
- default richness.

The catalog is the content boundary for later external game-data loading.

## Amounts and fields

Larger maps have longer ways and longer matches, so more lies on them. `DepositPlan` holds the one table that the drawn maps, the generated maps and the real places use. Between two sizes everything grows evenly.

| Map | Match should last | Start deposits last | Ferrous Ore / Volatiles / Silicates at a start | Contested fields | Rare fields |
|---|---:|---:|---:|---:|---:|
| 2 km | 30 min | 12 min | 5,500 / 3,500 / 4,000 | 2 | 1 |
| 3 km | 45 min | 18 min | 8,100 / 5,200 / 5,900 | 3 | 2 |
| 4 km | 60 min | 24 min | 10,800 / 6,900 / 7,900 | 4 | 2 |
| 6 km | 75 min | 30 min | 13,500 / 8,600 / 9,800 | 5 | 3 |
| 8 km | 90 min | 36 min | 16,200 / 10,300 / 11,800 | 6 | 4 |

The time counts at the full rate of one extractor per deposit, which takes enough trucks. On maps above 4 km half of the amount lies beside the base, and each of its two reserves holds a quarter.

A **field** is a place worth a fight:

- **A contested field** has one deposit of each raw material around a yard of 96 m for a Supply Depot and defences. Each deposit holds twice the amount of one beside a base and gives it 1.3 times as fast.
- **A rare field** has one deposit of 4,500 Rare Elements with such a yard. It gives 3.5 per second.
- **Transport.** Trucks, conveyors, storage and stock policies handle Rare Elements like every other raw resource. Nothing needs them yet. The status strip shows them from the first unit in the Command Core. All amounts stay readable from 1280 pixels up, in both languages:

  ![The status strip with Rare Elements in German and English at 1280 and 1920 pixels](evidence/rare-elements/strip.jpg)
- **Fairness.** The ways of both sides to a yard differ by at most 15 %, or the field has an equal partner on the other side. Where no field can lie in the middle, for example on a river, two fields share the amount of the middle one.
- **Ground.** Ore prefers the foot of slopes, Volatiles low ground, and Silicates the banks of a river or a rise. This is only a preference: if the ground is missing, the next best spot counts.
- **Roads.** On generated maps every field has a road.
- **Sectors.** Every field is one sector of its own.

The drawn maps have these fields since `central-divide.settled.v3` and `split-basin.settled.v3`, the real places since `.v2` of their keys, and generated maps with the rules `rules.directorate.strategic.v2`. Older maps keep their deposits, so saves, replays and favorites still show what they showed before. New Game no longer offers them.

## Deposit state

A resource deposit is an ECS entity carrying `ResourceDeposit`.

Authoritative deposit state contains:

- resource ID;
- world-space axis-aligned bounds;
- total quantity;
- remaining quantity;
- base extraction rate;
- richness multiplier;
- optional faction ownership;
- available/depleted state.

Deposits are finite. Remaining quantity is always clamped to the inclusive range from zero through total quantity. A zero remaining quantity is represented explicitly as `ResourceDepositState.Depleted`.

`ResourceDeposit.Restore` exists for persistence-friendly reconstruction of partially depleted or exhausted deposits.

## Extractor association

An extractor is an ECS entity carrying `ResourceExtractor`.

The component stores:

- target deposit `EntityId`;
- accepted resource ID;
- maximum extraction rate;
- optional faction ownership;
- enabled state;
- current extraction state.

The deposit reference uses the ECS generation-aware `EntityId`. Destroyed and reused entity slots therefore do not silently retarget an extractor.

Extractor state reports:

- ready;
- extracting;
- disabled;
- depleted deposit;
- invalid/stale deposit reference;
- resource mismatch;
- ownership mismatch;
- unavailable power;
- power-constrained throughput.

## Fixed-tick extraction

`ResourceExtractionSystem` runs in `SimulationPhase.Economy`.

Extractor iteration uses stable entity-index order. For every eligible extractor the effective rate is:

```text
min(extractor maximum rate, deposit base rate) * deposit richness
```

Requested quantity for the current tick is:

```text
effective rate * fixed tick duration
```

Actual extraction is clamped to the deposit's remaining quantity. This prevents over-extraction even when multiple extractors consume the same deposit during one tick.

No wall-clock time participates in extraction.

## How long deposits last

Two equal opponents on Hard played four matches with different seeds on every map, each for at most 90 minutes. [Deposits over time](GameplayTelemetry.md#deposits-over-time) explains the recording and how to repeat it. "Open" counts the matches that had no winner after 90 minutes. A "-" means that fewer than half of the deposits got that far.

| Map | Match, minutes | Minutes until half a start deposit is left: Ore / Volatiles / Silicates | Left in start deposits at the end | Start deposits emptied | Extractor works | Contested deposits used, first minute | Left in them | First shortage |
|---|---|---|---|---|---|---|---|---|
| Generated, 2 km | 51 to 72 | - / - / - | 51 % / 59 % / 64 % | 0 of 24 | 10 % | 0 of 24 | - | none |
| Split Basin | 41 to 80 | - / - / - | 51 % / 56 % / 58 % | 0 of 24 | 11 % | 1 of 24, 72 | 96 % | none |
| Generated, 3 km | 47 to 67 | - / - / - | 56 % / 63 % / 67 % | 0 of 24 | 8 % | 0 of 24 | - | none |
| Central Divide | 42 to 87 | 44 / - / - | 39 % / 43 % / 54 % | 0 of 24 | 12 % | 3 of 36, 64 | 97 % | none |
| Generated, 4 km | 45 to 90, 1 open | - / - / - | 51 % / 59 % / 66 % | 0 of 24 | 9 % | 0 of 24 | - | none |
| Cologne | 90, 4 open | 45 / 52 / 74 | 13 % / 3 % / 46 % | 4 of 24 | 11 % | 12 of 16, 64 | 97 % | none |
| Duisburg-Ruhrort | 40 to 42 | - / - / - | 61 % / 73 % / 72 % | 0 of 24 | 9 % | 0 of 24 | - | none |
| Rur Reservoir | 90, 4 open | 52 / 57 / 80 | 17 % / 13 % / 45 % | 2 of 24 | 10 % | 8 of 12, 70 | 97 % | none |
| Generated, 6 km | 54 to 90, 2 open | 56 / 60 / - | 37 % / 39 % / 58 % | 0 of 24 | 9 % | 6 of 36, 82 | 97 % | none |
| Generated, 8 km | 44 to 64 | - / - / - | 52 % / 59 % / 67 % | 0 of 24 | 9 % | 0 of 48 | - | none |

At the full rate of one extractor a start deposit lasts about 12 minutes and a contested one about 18. In a match it lasts four to seven times as long, because an extractor works only about a tenth of the time. For the rest it waits with a full output buffer until a truck takes the load. Hardly any extractor waits for power.

So these matches show no lack of raw materials, and the opponents reach for a contested deposit only after more than an hour, if at all. Nobody used Rare Elements. The amounts of a map therefore follow the full rate, which a player with enough trucks can reach.

These values belong to the maps before the amounts followed the width. The same series with the [amounts of the table](#amounts-and-fields), two or three matches on every map:

| Map | Match, minutes | Minutes until half a start deposit is left: Ore / Volatiles / Silicates | Left in start deposits at the end | Start deposits emptied | Extractor works | Contested deposits used, first minute | Left in them | First shortage |
|---|---|---|---|---|---|---|---|---|
| Generated, 2 km | 42 to 55 | - / - / - | 60 % / 71 % / 70 % | 0 of 18 | 8 % | 0 of 21 | - | none |
| Split Basin | 32 to 53 | - / - / - | 58 % / 66 % / 68 % | 0 of 18 | 10 % | 0 of 24 | - | none |
| Generated, 3 km | 50 to 80 | - / - / - | 62 % / 61 % / 72 % | 0 of 18 | 11 % | 0 of 33 | - | none |
| Central Divide | 44 to 89 | - / - / - | 54 % / 52 % / 67 % | 0 of 12 | 12 % | 0 of 28 | - | none |
| Generated, 4 km | 40 to 59 | - / - / - | 80 % / 83 % / 85 % | 0 of 18 | 9 % | 0 of 42 | - | none |
| Cologne | 90, 2 open | - / - / - | 59 % / 47 % / 74 % | 0 of 12 | 11 % | 0 of 8 | - | none |
| Duisburg-Ruhrort | 37 | - / - / - | 86 % / 91 % / 88 % | 0 of 12 | 8 % | 0 of 24 | - | none |
| Rur Reservoir | 90, 2 open | - / - / - | 58 % / 56 % / 74 % | 0 of 12 | 10 % | 0 of 14 | - | none |
| Generated, 6 km | 56 to 77 | - / - / - | 49 % / 52 % / 68 % | 0 of 12 | 10 % | 0 of 36 | - | none |
| Generated, 8 km | 47 to 90 | - / - / - | 58 % / 56 % / 73 % | 0 of 12 | 10 % | 0 of 44 | - | none |

No start deposit ran empty and no side ran short. The opponents still do not reach for a contested field. An extractor still works only about a tenth of the time, because one truck serves an order and a trip over 500 m takes three minutes for 110 units. At the full rate a start deposit lasts as long as the table above says. In these matches it lasts longer, until the opponents haul more.

## Time until a deposit is empty

| Place | What it shows |
|---|---|
| Tooltip of a deposit | amount, time until it is empty, and who extracts |
| Situation map, layer `Objectives` | a bar for the amount, a frame in the color of the side that extracts, and the time. The deposit under the pointer shows everything |
| Production overview, filter `Deposits` | own deposits, the one that is empty first at the top. A click leads to its extractor |
| [Warning](ActionableAlertsAndStrategicMap.md#deposit-warning) | three minutes before an own deposit is empty |

- **Rate.** `DepositWatch` takes the average of the last minute, so a short wait for a truck does not stop the clock. The first time appears five seconds after the first load.
- **Knowledge.** Places and first amounts belong to the map. Everything else needs an own extractor or sight of the ground, and an enemy extractor must be identified. Out of sight the last known state stays, marked as old and without a time. This also goes for the look of the deposit in the world.
- **Saves.** The last known states are not part of a save. After loading, deposits out of sight show their first amount and "not yet" as the time of the last look.

![Deposits with their time on the situation map, also in the grey and the blue and orange palette](evidence/deposit-time/map.jpg)

![The list of deposits and the text at the pointer in German and English](evidence/deposit-time/list.jpg)

## Ownership and eligibility

A deposit with no owner is extractable by any otherwise compatible extractor.

When a deposit has an owner, the extractor owner must match it. Resource type must always match.

Invalid entity references, resource mismatches, ownership mismatches, disabled extractors, and depleted deposits produce explicit extractor states and no extracted output.

## Output handoff

An extractor may reference an output entity carrying `InventoryStorage`. When an output inventory is configured, extraction is capacity-aware:

1. validate the output entity and inventory handle;
2. calculate the quantity the inventory can accept;
3. clamp extraction to that accepted quantity;
4. commit the inventory addition;
5. commit the corresponding deposit reduction;
6. emit `ResourceExtractionResult` for observation.

This ordering prevents a full, filtered, or stale output inventory from destroying extracted resources.

If no output inventory is configured, the existing `IResourceExtractionSink` remains the handoff boundary for scenarios that intentionally model extraction without storage.

Output state is explicit:

- `OutputUnavailable` — output entity, component, store, or handle is unavailable;
- `OutputBlocked` — no quantity can currently be accepted;
- `OutputConstrained` — only part of the normal tick output fits, so extraction is throttled.

A fully blocked extractor does not reduce its deposit. Partial capacity accepts only the storable quantity and preserves total resource conservation.

## Power integration

An extractor may also carry `PowerConsumer`.

When present, the current Infrastructure-phase power allocation is authoritative for extraction:

- `Powered` runs at normal extraction throughput;
- `Brownout` multiplies extraction throughput by the consumer's `OperationalScale`;
- `Offline` pauses extraction without reducing the deposit.

`PowerConstrained` reports brownout-limited extraction and `PowerUnavailable` reports a paused unpowered extractor.

An extractor without `PowerConsumer` preserves the existing behavior, allowing non-powered fixtures and future explicitly power-independent extractors.

## Diagnostics and read models

`ResourceExtractionMetrics` exposes:

- deposit count;
- depleted deposit count;
- extractor count;
- active extractor count;
- quantity extracted on the last tick;
- last-tick extraction rate;
- cumulative extracted quantity;
- currently blocked extractor count.

`ResourceExtractionDebugSnapshot.Capture` creates debug/read models in stable entity order.

Presentation may render these read models but must never mutate deposit or extractor simulation state.

`ResourceDepositDebugVisualization` draws deposit bounds and labels resource key, remaining/total quantity, and richness.

## Headless validation

Resource extraction requires only the simulation/ECS/world layers. Tests run depletion scenarios directly through `SimulationCoordinator` without creating graphics, audio, UI, or a window.

The resource test coverage includes:

- initial definition IDs and keys;
- normal fixed-tick extraction;
- richness scaling;
- exact depletion;
- already depleted deposits;
- stale deposit references;
- resource mismatch;
- ownership mismatch;
- multiple extractors sharing a deposit;
- deterministic repeated fixtures;
- long headless depletion execution.

## Benchmarks

`ResourceExtractionBenchmarks` is part of `ForgeLine.Simulation.Benchmarks`.

It measures complete Economy-phase extraction ticks with:

- 100 deposit/extractor pairs;
- 1,000 deposit/extractor pairs;
- 10,000 deposit/extractor pairs.

The benchmark is measurement evidence rather than a CI pass/fail gate.

## Architectural boundaries

Resource extraction is simulation-authoritative.

It must not depend on:

- Direct3D;
- windowing;
- UI;
- audio;
- presentation state.

Presentation consumes read models only. Storage, logistics, processing recipes, construction costs, Rare Elements, currency, and markets remain separate systems. Power is integrated only through the shared authoritative `PowerConsumer` contract.

## Vertical Slice resource presentation

The raw-resource presentation catalog now includes Ferrous Ore, Silicates, Volatiles, and Rare Elements. Rare Elements use stable `ResourceIds.RareElements` and are placed as contested deposits on Central Divide.

Resource simulation remains unchanged: finite quantity, extraction rate, richness, ownership, and depletion are authoritative in `ForgeLine.Economy`. Presentation derives `Untouched`, `Active`, and `Depleted` states into the render snapshot. Deposits are inspectable for hover/selection feedback but never enter the commandable player selection set.

Each resource family also exposes stable high/reduced mesh IDs, a material ID, and a strategic-symbol material ID for minimap/strategic consumers. See [World Asset Presentation](WorldAssetPresentation.md).
