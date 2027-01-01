# Settlement building damage presentation

[Documentation](README.md) · [Procedural settlements](ProceduralSettlements.md) · [Persistence](SaveLoadReplayAndRecovery.md)

Implementation in progress for #549. Game/Headless and targeted nonnative Presentation validation are recorded below. Full asset generation, native captures and performance qualification remain unperformed.

## Identity and knowledge

Civil buildings keep their original settlement-plan object indices. Health, material, four stages and navigation remain owned by `SettlementBuildingState`; presentation never changes their gameplay geometry. The actual stage-transition tick is recorded only when the stage changes, not for every subsequent health loss within that stage.

`SettlementBuildingKnowledge` observes the completed tick independently of any renderer. A faction learns a changed building only if all intelligence cells intersecting its original footprint are visible. A visible corner cannot reveal hidden parts. An unseen change preserves the last known stage, chunk revision and immutable snapshot. The other faction owns a separate history.

Known records contain a stage and the tick at which that condition was observed. They include a causal transition tick only when that transition was witnessed in its original tick. Old damage discovered later has no witnessed time and cannot manufacture a new collapse, sound, fire or light. Repeated observation of the same stage returns the same cached snapshot instead of rebuilding the map. All arrays handed to presentation are read-only owned copies; no view references live health or intelligence.

The simulation-side presentation capture takes the faction snapshot into `PresentationFrame.SettlementDamage`. Background preparation and rendering may read only that captured value. Free frame slots release it. Save/load/replay reconstruct the same global transition clocks and faction histories through commands under authoritative schema 25; older state schemas fail explicitly. Envelope 1 / payload 16 remain unchanged.

## Authoring and rendering work still to qualify

The current kit has 58 building appearance models across 13 original authoring forms, each with three LODs. `Author-Settlement.py` derives damaged, ruined and rubble geometry from the original resolved recipes and wall/floor/roof/fitting parts; `--damage-only` leaves intact exports and textures untouched. Industrial upper-surface classification applies only to derived output. Existing shell/hit models remain their own intact baseline. Every derived LOD retains its original normalization bounds and pivot, so rubble is not expanded back to the original height. Tall rubble includes the grounded retained core. The 23 large appearances also receive four clipped structural sections, with interpolated original UVs and normals. This is 522 stage meshes plus 276 section meshes, all sharing the original material. `damage/damage-exports.json` reports the output; nothing has been generated or qualified yet.

The source palette still permits 192 assets. The runtime binding allowance explicitly adds 174 stage base looks and 92 structural-section base looks, rather than inserting them into procedural model selection. CPU residency invalidates only affected known chunks and separates factions even when their revision numbers coincide. The GPU path retains 24-byte immutable scenery items. Marked landmark buildings reuse their unused thinning-rank bits for original plan index plus one; vegetation keeps its original rank. Mark bit 4 distinguishes this mapping from arbitrary scatter with building assets. The two-bit stage table follows original plan slots, at most 2,048 words, instead of scaling with up to a million plants. Original looks keep their numbering; three derived looks are appended for each original building appearance. Choose, count and write resolve the same copied stage for main, shadow and motion views. Local-light blocker boxes also follow the copied known stage: low rubble stops blocking, while tall cores keep a centered 40% box rooted at its previous base. Their cache retains only source geometry and faction/revision/session scalars, without another knowledge-view owner. History rollback resets both boxes and packed stage words. Actual buffers, copied views, loaded geometry and retirement overhead still require coordinated measurement before acceptance.

The original plan prefix and appended yard props have an explicit validated identity mapping. Damage leaves the existing map instances and gameplay identities unchanged; temporary sections and marks have separate visual-only identities and no selectable targets. At most 16 witnessed collapses, eight 18-second ruined-building fires and 32 known scorch marks are admitted, nearest-camera first with original object index as a tie-break. Reused bounded priority queues hold only those16/8/32 candidates; they do not allocate and sort a list of every known ruin each frame. Large blocks drop four sections with 0.35-second offsets inside the same 3.2-second collapse window. Their geometry and shadow submissions share the caller's caster/draw limits. Auxiliary geometry, instance buffers, uploads and shadows have separate diagnostics and contribute to aggregate counters.

Dust, finite fire and smoke enter the existing particle submission, capacity, coverage and emitter admission. A bounded page overlay shares original immutable instance pages; it neither copies the full gameplay picture nor creates an entity index. It carries a small clock/session header without scenery, intelligence or live simulation references. Active effects and falling sections additionally require the complete current footprint to be visible in the copied faction intelligence. Losing sight stops them; returning sight uses the original witnessed age, without restarting their clock. Known static scorch survives hidden damage as part of the last known final form. No new effect IDs or particle forms are added. First publication, old discovery and restored sessions show final geometry and known scorch without replaying a destruction burst. Fire/dust lifetimes use copied witnessed age. Low omits optional transitions/particles through the existing quality controls while keeping the same final damage state.

Before acceptance, run state/model/LOD coverage, both-faction hidden damage, genuine command-based save/replay, old checkpoint projections, original-ID and unchanged-intact export checks. Capture every family at 120 m / 420 m and Low/Medium, and measure ten real transitions in one second in a coordinated isolated slot. Hardware and human visual acceptance remainders must remain explicit in #583. Complete exact-head canonical validation and GitHub CI are still required.

## The four states of every family

`SettlementDamageFamilyCaptureTests` shows each of the 13 families as one building in its four states, at 120 and 420 m. Set `FORGELINE_SETTLEMENT_CAPTURE_OUTPUT` to a new folder and commit all changes first. Every picture has four quarters: intact and damaged above, ruined and rubble below. The test fails if two states give the same picture.

Pictures with software rendering at Low: [120 m](evidence/settlement-damage/states-120m.jpg), [420 m](evidence/settlement-damage/states-420m.jpg). Every building is enlarged, and the pictures have no ground. What they show:

- All four states can be told apart in every family and at both distances.
- Walls break from the top. Every bay of 3 m has a slanted break of its own, and everything below it stays. A few narrow strips of window frames and ledges still stand out from a broken wall.
- A ruin has no roof left. Its pieces lie on the floor.
- The upper floors of a ruined office break as well. Every 6 m they end at a height of their own, so the ruin has steps instead of a new flat roof.
- Towers (`water_tower`, `smokestack`) break at about one height all around. Damage takes the top of the chimney and opens one side of the water tank. Rubble leaves a stump.
- `house_shell` is a ruin from the start, so each state lowers its walls further.

`build/settlement/damage.py` derives the models, and `python build/Author-Settlement.py --damage-only` writes them.

## Ten collapses at once

`SettlementDamagePerformanceQualificationTests` lets ten houses collapse within one second of a running game, three times each at Low and Medium, at 120 and 420 m. Measured on the reference machine at 1920x1080 with commit `dcb01896`. Times in ms as p50 / p95 / longest; the CPU time is the whole frame cycle.

| Quality, distance | Phase | CPU | GPU |
|---|---|---|---|
| Low, 120 m | intact | 0.84 / 3.84 / 31.9 | 0.74 / 1.39 / 3.34 |
| | collapsing | 0.96 / 2.04 / 50.9 | 0.90 / 0.95 / 1.55 |
| | ruined | 0.93 / 1.30 / 3.0 | 0.79 / 0.84 / 1.05 |
| Low, 420 m | intact | 0.71 / 1.99 / 34.1 | 0.65 / 0.70 / 1.03 |
| | collapsing | 0.95 / 1.72 / 81.7 | 0.70 / 0.80 / 1.13 |
| | ruined | 0.79 / 0.97 / 1.5 | 0.75 / 0.76 / 0.97 |
| Medium, 120 m | intact | 2.01 / 5.00 / 32.1 | 1.96 / 2.27 / 4.29 |
| | collapsing | 2.26 / 2.80 / 34.7 | 2.21 / 2.67 / 3.38 |
| | ruined | 2.10 / 2.34 / 6.3 | 2.07 / 2.15 / 2.48 |
| Medium, 420 m | intact | 1.45 / 3.34 / 31.8 | 1.43 / 1.50 / 1.94 |
| | collapsing | 1.86 / 2.57 / 124.3 | 1.57 / 1.77 / 2.14 |
| | ruined | 1.60 / 1.82 / 14.9 | 1.57 / 1.62 / 1.91 |

- Ten collapses stay far inside the budget of 16.7 ms: 2.80 ms on the CPU and 2.67 ms on the GPU for 95 of 100 frames.
- 3 of about 26,800 frames took more than 50 ms on the CPU while houses fell, the longest 124 ms. The graphics card had no such frame. The simulation fell behind by 70 ms at the same time in the longest case. The cause is not known.
- The houses fell within one tick and 29 to 168 ms. The simulation was never more than 70 ms behind (limit 100 ms).

## Targeted Game baseline

The first coordinated slot built Game.Tests and Headless in Release with zero warnings/errors. The 21 knowledge/destruction cases and one current/historical checkpoint test passed, without skips. This includes hidden changes, independent factions, full-footprint observation and actual artillery-command save/replay reconstruction. A separate observer-free console probe captured schema-25 hashes at Validation seed 2026 ticks 0/20 and seed 831 tick 4. Each unchanged snapshot projected only its schema number to 24 and 23 reproduces the historical goldens; no domains were removed.

These are precommit dirty-source results on base `a0396cdf`, with per-file hashes held unchanged during each run in `artifacts/549-focused-20261229T052840595`. The checked Game changes were subsequently committed by Dave as `665528bf`; the binaries and probe records remain honestly bound to their precommit source. The Presentation schema assertion uses the independently captured seed-831 value but has not been executed in this slot. The shared schema/version must be aligned after the parallel #550/#551 integration.

## Targeted visual-source contracts

On dirty base `665528bf`, Presentation.Tests compiled in Release with zero warnings/errors and 11 new nonnative cases passed. They cover stage asset naming and stable projection, CPU cache/faction isolation, compact GPU field metadata, local-light box selection, nearest-first bounded transitions, first publication/recovery, current sight loss and reappearance at the original age, shared immutable instance pages and ten-collapse effect admission with reduced Low work. The native GPU equivalence case and generated-asset coverage case were compiled but deliberately not executed.

Two small Python source contracts passed using the existing interpreter: grounded low rubble/tall cores across six low-detail forms, and nonempty clipped sections within original bounds for office/water tower. They wrote no assets. The complete 58-appearance/three-stage/three-LOD matrix, actual 798 exports and intact byte reproduction remain pending. Logs, the earlier compiler/analyzer findings and the corrected missing-environment-chunk fixture are retained in `artifacts/549-presentation-focused-20261229T054808345`; source manifests were unchanged within the final runs. These results establish neither image readability, native shader correctness nor frame/memory budgets. No capture, performance, full canonical or final-acceptance claim is made.

The subsequent coordinated follow-up built Presentation.Tests in Release with zero warnings/errors and passed14 nonnative cases on frozen dirty base `3fbaf993`, recorded in `artifacts/549-reset-packing-focused-20261229T062557106`. This includes the preceding11 cases plus actual local-shadow session/history reset, packed-stage history reset and original-plan-slot indexing that differs from GPU item order. The existing camera test additionally verifies the ID tie-break at the admission boundary. The first helper build missed a WorldTables import; the corrected run and unchanged per-file manifest are retained. The native parity extension was compiled but remains unexecuted. These are precommit results, not a clean-head/native/performance claim.
