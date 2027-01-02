# Combat and industrial rendering

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

## Runtime contract

Completed combat events and copied gameplay state feed presentation only. Existing explosion, smoke, dust, supply/refuel/rearm and wreck mappings remain in place. The catalog contains 50 concrete effect kinds sharing 37 existing effect meshes and eleven material families. Weapon effects add no source assets or compiled format changes. Effect ID 40 carries the bounded projectile-smoke trail from #546; weapon effects retain IDs 41–49.

## Weapon readability

Rifle, autocannon, tank cannon and artillery have separate flash colors, sizes, particle counts and short smoke puffs. Their effect lifetimes retain the existing four-tick pool bound: the 512-slot, 128-shots-per-tick sustained-load test must still accept every flash. Rifle tracers use 4.5 m streaks at 14 m spacing; autocannon tracers use thicker orange 3 m streaks at 8 m spacing. Each shot admits at most sixteen segments, through the existing endpoint and midpoint visibility checks. Tank and artillery fire also lift dust from the sampled ground under their vehicle.

Eight surfaces select distinct earth, sand, snow, concrete, brick, wood, metal and water effects. Visible vehicle classes select metal before a generic material fallback. Terrain uses its material weights, optional authored `ImpactSurface`, and the actual river depth. Static settlements use the known model identity and its oriented footprint; an unknown model or material falls back to earth. An immutable per-session multilevel bucket index avoids a full-map scan for each impact, preserves smallest-footprint/first-object tie ordering, and allocates no managed memory during warmed queries. This is presentation metadata and never changes collision, damage or navigation.

Damage resolution copies the existing `ArmorDamageResult` into the transient `DamageApplied` event. Presentation uses its completed damage fraction: at most 25% draws a long spark ricochet, above 25% draws a hot penetration core with short sparks and soot. No facing or damage calculation is repeated. A fully stopped hit can carry this result with zero event amount; positive damage alone still changes hit totals, damage totals and retaliation. Practice progress, damage alerts and developer acknowledgements retain their positive-amount condition. Combat event metadata is neither authoritative saved state nor a new persistence schema.

Only a currently visible target at a currently visible impact can publish its armor result. A hidden shooter contributes no identity, direction, muzzle flash or casing through the new path. Spent casings use a small tumbling procedural cylinder with analytic gravity and a 75 m draw limit. They use the existing bounded effect pool and particle stream, allocate no new texture, and disappear with the effect lifetime. Particle quality, Low admission and mesh fallback remain the existing controls.

Combat visibility, source and target poses, muzzle placement, surface class and audio authorization are copied in the event's completed tick. Background preparation retains these value-only facts beside the corresponding events when it merges skipped ticks. Later death, movement or discovery cannot erase a previously observed shot or disclose a shooter that was hidden when it fired. Capture and preparation use separate sight and socket caches; no full entity registry is retained per skipped tick. Pause, rewind and frame discard keep the event and fact lists aligned.

### Qualification inputs

Keep canonical `BattleOpenField` unchanged for before/after costs and screenshots. `WeaponEffectsGalleryV1` is an additional versioned functional fixture on the same visible OpenField layout. It adds four muzzle families attached to real visible fixture units, two segmented tracer families, near casings, separate ricochet/penetration examples and eight surface samples. Its extra twenty-two effects are explicitly a different input, not an identical performance comparison. Capture it at 120 m for source/result readability and 40 m for casings, alongside the canonical Low/Medium OpenField captures. Retain the actual captured source revisions. Named reference-machine timing remains open in #583 when that machine is unavailable.

Gallery sources choose the nearest visible real actor of each family, with stable entity identity breaking ties. The native runner and actual owner preserve their authored one-tick (0.05 s) particle phase; canonical scenes retain their existing two 0.1 s priming steps. The gallery phase is part of the serialized recipe identity. Admission tests check every family's position and flash color at the actual 120 m camera, including Low quality. A capture frozen after the flash lifetime cannot establish muzzle readability.

Focused checks are `ArmorResultEventTests`, `WeaponEffectReadabilityTests`, existing `VfxPresentationTests`, `ParticleEffectSubmissionTests`, and the native procedural-casing contract. Complete the canonical validation in `Development.md` and require the complete exact-head `build-test` before integration.

For isolated CPU material-query qualification set `FORGELINE_WEAPON_IMPACT_MEASUREMENT_OUTPUT` and run `WeaponImpactQueryQualificationTests` on a clean rebuilt revision. It alternates indexed and reference queries over 128 impacts in a dense settled town, uses sixteen warmup batches and 128 measured batches, checks identical answers and zero warmed indexed allocations, and records the built version plus map fingerprint. It is a supplemental microbenchmark, not a live-match or named-reference result.

### Weapon-effect qualification results

The [portable records and reproducible extraction probe](qualification/weapon-effects/README.md) retain actual source identities: baseline `d5cd828c755c8bd1bb83f915b5703885d5112df9`, CPU/canonical rendering `8c6790b37652e56ce3bb30ac280d73c8dfe5b04f`, and corrected gallery `9e0885a73dddb12e66e10b1b846d67682dfdbede`. Later documentation commits do not rename those captures.

The dense-settlement extraction probe runs the same 128 impact positions against exact baseline/current DLLs in before/after/after/before order. Every measured burst admits all 128 impacts at genuinely visible cells. Each run matches the authoritative control hash; all four runs share the input-position and final-state hashes. The controlled sensor and synthetic impacts make this a supplemental extraction workload, not a natural battle firing peak.

| Completed-tick extraction | Baseline runs (ms) | Current runs (ms) |
| --- | ---: | ---: |
| Median | 0.19325 / 0.14575 | 0.38660 / 0.44065 |
| p95 | 0.48830 / 0.28550 | 0.75430 / 0.54830 |
| Maximum allocated bytes per measured tick | 74,304 / 74,304 | 74,352 / 74,352 |

The additional surface/effect work has measurable CPU cost. Separately, the indexed/reference material microbenchmark over 6,009 authored settlement objects returns identical answers with zero warmed query allocations: p95 is 0.1907 ms indexed versus 7.8060 ms full scan per 128 queries. That comparison measures the lookup implementation, not a game-version speedup.

Canonical OpenField native captures use 1,920 × 1,080, Low/Medium, 120 m, 64 warmups and 512 measured frames in the same ABBA order. Particle-pass p95 is 0.028448 / 0.028800 ms before and 0.028832 / 0.028544 ms after on Low; Medium is 0.042656 / 0.042816 ms before and 0.042944 / 0.042944 ms after. These local static observations do not qualify a natural firing peak or the reference-machine performance gate. Canonical [Low](evidence/weapon-effects/open-field-low-120m-8c6790b3.png) and [Medium](evidence/weapon-effects/open-field-medium-120m-8c6790b3.png) pixels match the baseline exactly; scene/recipe fingerprints differ, so complete payload equality is not claimed.

The corrected gallery supplies separate [120 m](evidence/weapon-effects/gallery-medium-120m-9e0885a7.png) and [40 m](evidence/weapon-effects/gallery-medium-40m-9e0885a7.png) functional views. All twelve canonical and eight corrected-gallery native/WARP cases pass structural checks and two exact repeated readbacks. WARP requested Medium resolves to Low and therefore checks capability fallback rather than native Medium parity. The earlier eight gallery cases are retained in the portable record but rejected as muzzle evidence: their canonical 0.2 s priming had already expired the flashes. Corrected admission tests count each family's flash at its own position in the actual 120 m view, separately from existing projectile particles.

**Decisions to review:** accept the measured extraction overhead; inspect source/result readability and near casings in the separate gallery; qualify natural overlapping firing peaks and named reference-machine cost through #583. Structural checks, exact repeatability and admission tests do not supply human art acceptance.

Running ProductionFacility or UnitProductionFacility state must also resolve an Operational building. Smelters use slag_outlet, refineries process_tower, ammunition factories exhaust and vehicle factories motion_loading_door. Steam uses six smoke particles per descriptor, welding six sparks; existing validated lifetime/radius/speed bounds apply. Compiled sockets are transformed through copied scale/rotation; unavailable sockets use bounded height offsets. Stable full entity identity maintains emitter continuity. Idle, unpowered, hidden or removed factories stop publishing effects.

Existing mechanical presentation owns wheel movement, turrets, recoil, loading doors, damage/wreck transforms and render interpolation/LOD. Effects reuse those copied actors and compiled anchors. No skeletal system, authoritative machinery state or physics animation is introduced.

## Budgets and readability

Transient VFX retains 2,048 pooled slots. Snapshot publication is capped at 4,096 requests, with discarded requests diagnosed separately. GPU particles have limits of 16,384/65,536/131,072/262,144 for Low/Medium/High/Ultra and fill limits of 0.5/1/2/2 frame areas. Supported mappings rejected by admission are suppressed; they cannot bypass fill limits with a mesh explosion flood. Disabled, unsupported or unavailable mappings may draw at most 32/64/128 mesh effects by tier, or 128 for Disabled/no backend. Hidden copies consume neither fallback admission nor visible effect identity.

Initial particle radius is bounded at sixteen metres and, for the layers of an explosion, at 5–10% of the picture height; the fill limit of each tier is unchanged. See [layered explosions](BattlefieldEffectCatalog.md#layered-explosions). Smoke uses existing bounded alpha and soft intersection fade. Particle sorting remains approximate by emitter anchor. Production perspective reconstruction uses -Projection.M33 and Projection.M43. Opaque depth rejects particles, particles do not write depth, and UI/selection overlays follow scene output. The overlay remains the source of critical feedback.

DecalPool accepts TireTrack, TrackedVehicle, Crater, Scorch and Hit (combat uses only the tracks and Hit; craters and scorch marks are [lasting ground marks](#lasting-ground-marks)) on Ground or Receiver. Default limits are 512 active, 16 per 256m anchor cell and 128 published marks. Ground marks require visible center/corners; receiver marks retire immediately on hidden/dead/reused identity. Marks are not selectable, do not cast shadows, cap strength at 0.65, and fade over the final fifth of their lifetime. Missing compiled resources skip the mark instead of drawing an opaque cube.

Other armored/structure hits request 1.2m receiver marks lasting 400 ticks. Receiver anchoring uses a dominant-axis proxy face; hidden source positions are not read. Owned moving vehicles request tracks once per eight ticks with lifetime 200 ticks and strength 0.28. Existing movement history rejects idle frames and large teleports. Ground bias/normal alignment is cosmetic and never changes height, terrain control maps, navigation, collision or combat.

Settings retain particles.quality and FORGELINE_PARTICLE_QUALITY; profile changes apply on renderer recreation. No new decal preference or schema migration is added. Diagnostics include PublishedEffects/DiscardedSnapshotEffects, DecalMetrics (active/capacity/published/cells/spawn/drop/expire/retire/migrate), particle SuppressedEffects/FallbackEffects and instance SkippedDecalResources. Reference exports include decal counts and completed-fence particle pass distributions; a stale raw graphics timestamp is not a sample for a frame that submitted no particles.

## Lasting ground marks

Craters, burnt ground and the things that lie around after a fight stay for the whole match. `BattleTraces` in the game remembers them for every side in a `GroundMarkField` with chunks of 256 m, and the way of vehicles in a `GroundTrackField`. DecalPool only keeps hit marks on units and the fresh tracks right behind a vehicle.

| Event | Mark |
| --- | --- |
| Artillery shell | crater, 5 m radius |
| Missile or attack drone that misses its target | crater, 3.3 m radius |
| Mortar shell | crater, 2.2 m radius |
| Tank gun, missile that hits | scorch mark, 2.2 m radius |
| Hand grenade | scorch mark, 1.3 m radius |
| Lost vehicle | burnt ground, 6.5 m radius, and parts of the vehicle beside it |
| Lost drone | burnt ground, 2.5 m radius |
| Lost building | burnt ground, 6 to 16 m radius by building size |
| Lost squad | helmets, a pack, a rifle and bandages |
| 30 shots of soldiers in a square of 16 m | cartridge cases, or empty crates behind machine guns, missiles and mortars; at most three times per square |

**Limits:** a chunk holds at most 256 marks, at most 12 of them things that lie around, and a match at most 1,024 chunks. A hit close to an existing mark of the same kind merges into it: the mark grows by 6%, up to 1.6 times the radius of the hit, and gets a little darker. Two craters of similar size that touch become one mark with two bowls. With more than 224 marks in a chunk every new one takes an eighth of the strength of the eight smallest and faintest ones, so a mark disappears in small steps and never at once. Snapshots share the immutable chunk arrays; only a changed chunk is copied.

**Tracks:** a ground vehicle leaves a piece of track for every four meters that it drives on open ground. Soldiers, drones and aircraft leave none, and neither does a vehicle on a bridge. Driving along an existing piece wears it down further, so a road that a column uses all match long takes no more room than one vehicle needs. A chunk holds 512 pieces of 12 bytes. The oldest 128 fade when it is nearly full.

**Holes in runways** lie on the deck of an airfield and not on the ground, so no ground texture can show them. They are always drawn sharp, from any distance, until they are filled. They take at most a quarter of the marks that a frame can hold.

**What a side knows:** a side gets a mark when it sees the place at that moment. All others wait, at most 512 of them, until somebody looks there. Marks then stay visible after sight is lost. A side knows the tracks of its own vehicles, and those of others where it saw them drive. It never learns afterwards where an unseen vehicle has been.

**Saves:** marks and tracks belong to the state of the match (`world.battle_traces.v1`), so a loaded match shows the same ground. They do not change terrain height, movement, cover or selection. The cover that a crater gives comes from [derived cover](CoverAndVisualOcclusion.md).

**Shapes of craters:** there are eight, turned by their place. They differ in the height of the wall, the depth, the outline and the rays of thrown earth, which reach 1.5 times as far as the crater. A new crater takes a shape that no crater within 24 m has. The middle is burnt dark. Where the ground lies less than 1.2 m above the next water, water stands in the bowl. Grass is gone in the inner 60% of a crater and in the inner 85% of burnt ground.

**Things that lie around:** `BattleLitter` draws them as small models, the nearest 96 within 400 m of the place that the camera looks at. `build/Author-BattleLitter.py` builds the four models.

## Wrecks

A wreck goes through three phases, counted from the tick in which the unit was lost, so they continue after a save is loaded.

| Phase | Time | Look |
| --- | --- | --- |
| Burning | 30 s | nearly black, flames and heavy smoke |
| Smouldering | to 150 s | dark grey, heavy smoke up to 90 s and then light smoke |
| Cold | after that | rust and pale ash, no smoke |

Vehicles with a turret have several wrecks: a burnt-out shell, one with open hatches and one whose turret lies beside it. Tracked vehicles also have one that has lost a track. Which one appears depends on the unit that was lost. `build/Author-VehicleWrecks.py` builds them from the parts of the intact vehicles; run it again after a kit of a vehicle has changed. Wrecks that belong to a map keep the shell.

A shell shows which vehicle burnt: it stands on bare rims, its gun hangs, glass, canvas, load and aerials are gone, and the fire has broken through the roof or the engine deck. Trucks and the jamming vehicle only have this look. From far away it is drawn in a form with about half the triangles.

![Every burnt-out shell beside its vehicle](evidence/battle-traces/vehicle-shells.jpg)

![Before and after a barrage](evidence/battle-traces/before-after.jpg)

![The three phases of a wreck](evidence/battle-traces/wreck-phases.jpg)

## Drawing marks

Terrain, roads, buildings and light clusters draw the marks as part of their own surface, before the light falls on it. A mark changes color, relief, roughness and shading, so shadows and lamps lie on it as on everything else. [Lasting battle marks](adr/LastingBattleMarks.md) explains the choice.

| | Low | Medium | High and Ultra |
| --- | ---: | ---: | ---: |
| Sharp marks at once | 256 | 1,024 | 1,024 |
| Ground textures (0.35 MB each) | 24 | 64 | 128 |

- **Ground textures:** each chunk with marks or tracks in view gets one texture of 512 by 512 points. It holds everything that lies in the chunk, so the time for a picture does not depend on the number of marks. Up to two are painted beside the frame at once, and a frame takes over at most one. A place under fire gets a new texture twice a second at most.
- **Sharp marks:** near the camera, craters and burnt ground are drawn one by one with their full shape. They stand in the same clusters as the [local lights](adr/ClusteredLocalLights.md). The border lies where a point of the texture covers 2.2 pixels, about 240 m away at 1080p with the usual camera. When more marks are in view than the limit allows, the border comes closer.
- **Walls:** a mark is never drawn out over a steep surface. Walls and foundations near an impact get soot and earth that thin out with the distance, and no crater.
- **Units stay clean:** vehicles, soldiers, plants and effects ignore the marks.
- **Soil:** gravel, rock and pavement show tracks at less than a third of the strength that grass and earth do. In snow the lasting tracks are half as strong, because [snow has its own tracks](MapClimates.md#winter).

Without directional shadows the materials have no lists to read. Then the particle draw shows craters and burnt ground as before, without tracks. `EffectsBarrage` contains the impacts of a synthetic 45-minute battle around one place and the tracks of the vehicles that fought there: [before and after, from above](evidence/lasting-battle-marks/battlefield.jpg), [close](evidence/lasting-battle-marks/close.jpg). Pass time on the reference machine has not been measured.

## Verification and evidence

Portable results are in [combat-industrial-effects.json](qualification/combat-industrial-effects.json). The measured rendering source is 949659b0c7629a95023f80d003a25868497ff5eb; the packaged source 246305c8f6376d66313ce4a70c246a2cd3d1eda9 differs only in the corrected existing fallback test expectation. Full Release tests: 1,909 passed, nine skipped, zero failed. Native perspective-depth tests, production parity, mechanical interpolation, visibility, missing-resource handling, 10,000-operation decal churn and fallback saturation are included. Release build had zero warnings/errors. Architecture checks covered 42 projects.

Native qualification contains 18 hardware captures (two scenes, three profiles, three zooms), four Disabled-particle fallback captures, two software captures and two extracted-package captures. Fixed hardware states pass eight exact readbacks; software states pass two. Package images match the equivalent native Medium/NormalGameplay pixel and PNG hashes. The reproducible development package contains 492 qualified assets and passes a 1,000-extra-instance client smoke check.

EffectsBarrage deliberately injects 1,024 copied effects over the existing IndustrialBase fixture. IndustrialEffects uses frozen working presets, while separate tests run actual production and compare its results with presentation absent. Both request 64 vehicle tracks, of which the default cell cap admits 32, and both contain the lasting marks described above. These are synthetic load fixtures, not natural battle placement or art goldens. Inspection of Medium frames found selection rings and HUD still visible; an earlier overflow cohort was rejected because fallback explosions blanketed actors. The corrected depth input also changes visible particle output, so old pixels cannot qualify the final rendering source.

Earlier paired 128-warmup/512-sample moving-camera measurements retained three baseline variance trends and three regressions above the existing 15% threshold. They are recorded without retuning or discarding the threshold. Final static source measurements establish bounded functional cost, not a controlled speedup, sustained 60 FPS or performance acceptance. The D3D12 debug layer was unavailable in hardware captures; zero reported messages do not establish debug-clean execution. Long battles, natural overlapping smoke, object-hit art quality, continuous camera/frame pacing and full-match readability remain unqualified.

## Reproduction

Build Release, run the solution tests and existing architecture/version checks before capturing. Use a clean committed tree and a new output directory:

```powershell
./build/Invoke-RtsReferenceQualification.ps1 -Capture -Scenes EffectsBarrage,IndustrialEffects -Profiles Low,Medium,High -Zooms CloseTactical,NormalGameplay,Strategic -Displays 1920x1080 -Warmups 32 -Samples 128 -RepeatCaptures 8 -OutputRoot artifacts/effect-reference
```

Repeat with -Profiles Medium -ParticleQuality Disabled for the fallback path; use -Software -Profiles Ultra -Displays 640x360 to verify capability fallback. Use -CameraPath Sweep and paired runs with -Warmups 128 -Samples 512 for moving-camera performance comparisons on matched hardware. Retain variance and failed comparisons.

```powershell
./build/Publish-PreAlpha.ps1 -OutputRoot artifacts/effect-package -VerifyReproducible -RuntimeAssetRoot assets/runtime
```

Extract the development archive into a fresh directory, run its client with --smoke-test --render-stress 1000, then capture with -ClientPath and -RuntimeAssetRoot pointing exclusively to the extracted package. Structural checks, exact fixed-state pixels, human art acceptance and performance gates remain separate results.

Final paired Sweep captures at 56ff7fed43530b9fceff06297ff5433e0f85a5aa (same rendering code as 949659b0c7629a95023f80d003a25868497ff5eb) use 128 warmups, 512 samples and eight exact readbacks per case: two scenes and tactical/strategic zooms in each of two runs. All eight captures are structurally valid; all four paired comparisons are comparable, with zero trends beyond 15% and zero unqualified cases. This establishes repeatability for the final moving stress workload, while the earlier master comparison remains historical and does not prove a final-source before/after improvement.
