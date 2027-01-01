# Battlefield effect catalog

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

## Ownership and source audit

The completed-tick extractor is the sole event consumer. Renderers consume its
copied, viewer-authorized instances, never combat or logistics state directly.

| Source | Treatment | Identity / visibility |
| --- | --- | --- |
| ShotFired | one muzzle emitter; heavy-weapon ground dust | current tick, source or event position visible |
| Hitscan shot followed by matching impact | one connecting tracer | both endpoints must be visible |
| Flak shell that bursts in the air | bright streaks from both barrels, a flash and a dark puff for every third shell | visible place, or an own flak tank fired it |
| Impact | surface fragment layer plus heavy-weapon blast | impact position/target authorized independently of shooter |
| ProjectileState / IndirectFireProjectileState | existing projectile mesh | current authorized projectile only |
| Newly observed wreck | blast, debris, dust; sustained smoke/fire from wreck state | full entity generation, once; no collision-bearing debris; a building that was visible also [collapses](CombatAndLogisticsVfx.md#building-collapse) |
| Damaged / Critical | smoke, fire and restrained sparks | only current visible read model |
| Fast rotor, low rotor | a soft disc; dust, snow or spray that runs outward | follows from the copied pose, see [Helicopter motion](HelicopterMotion.md) |
| Actual vehicle displacement | low ground dust | contiguous visible extraction history; no dust from idle/teleport |
| Cargo Loading / Unloading | existing transfer meshes at cargo socket | authoritative lifecycle, current visible entity |
| Fuel / ammunition fraction increase | existing transfer/refuel/rearm meshes | completed transfer only; never initiates gameplay |
| Infrastructure Disabled / Restoring | existing infrastructure state geometry | actual StrategicInfrastructureState; no inferred damage or repair |

Impact fragments and the blast are separate deliberate layers, not two copies
of one particle emitter. Vehicle/building burst and debris remain distinct
mesh layers. Sustained smoke/fire must not also be spawned as transient wreck
layers. Terrain visibility is rechecked for retained pool entries each tick.

## Visual contracts

Reuse the 36 stable effect IDs and their compiled mesh/material fallback.
Explosions play the [picture sheet](#the-picture-sheet). Everything else needs no
atlas or external source: procedural smoke, dust, sparks,
blast, heavy muzzle and fire use the existing 64-byte initial-condition stream.
The limits of the particle count, 2048 emitter identities and the single draw
remain. Directional plumes use copied rotations;
smoke rises slowly, dust spreads low, sparks lose brightness quickly, and
blast heat transitions into dark smoke. Large events retain normal-view
readability while strategic distance suppresses detail under existing policy.

The billboard solution remains the bounded baseline. Volumetric smoke is
deferred until equivalent native captures demonstrate a material intersection
or parallax deficiency and profiling establishes a target/time/memory budget.
A future alternative must reuse graphics-owned depth/lifetime contracts;
neither a second scheduler nor gameplay-affecting debris is justified here.

## Layered explosions

An explosion is a list of layers in `ParticleEffectLayers`. All layers share one
emitter clock; each has its own delay, count, lifetime, radius, speed and launch
direction. Smoke starts its particles one after the other, which draws a column.

| Class | Effect kind | What the player sees | Lasts |
| --- | --- | --- | ---: |
| Small arms | `ImpactDirt` | a small puff of earth | 1.5 s |
| Tank gun | `ExplosionSmall`, `ImpactExplosive` | a short flash, a ball of fire, a kick of earth | 3.2 s |
| Artillery | `ExplosionMedium` | a dark fountain of earth, clods with trails and a wide dust ring, little fire | 6.4 s |
| Vehicle loss | `ExplosionVehicle` | fireballs, thrown parts and a black column | 9.5 s |
| Ammunition | `ExplosionAmmunitionSecondary` | a white flash, small fireballs that jump away, showers of sparks one after another | 7.5 s |
| Building loss | `ExplosionBuilding` | the largest flash and fire, a low dust cloud, the tallest column | 16 s |

### The picture sheet

Fireballs, smoke, earth, rings, sparks and debris play frames of one sheet with
256 pictures of 128 x 128 pixels. `ExplosionSheet` lists the clips.

- **Source.** `python build/Author-Explosions.py` simulates every cloud with a small
  gas solver (NumPy) and draws it from the usual camera angle. The recipe is
  [`explosions.sheet.json`](../assets/source/vfx/authoring/explosions.sheet.json).
  Every clip has a seed, so the same recipe gives the same sheet. A full run takes
  about ten minutes.
- **Light.** The sheet stores how bright a cloud is with light from each of six sides.
  The shader mixes them by the direction of the sun, so clouds are lit like the scene
  at every time of day. Glow is stored separately and needs no sun.
- **Fire.** `FireColor` turns the stored glow into light, from dark red to pale yellow. It rises
  ever more slowly with the heat, because a fireball is hot all over in its first .4 seconds and
  would otherwise be one white area. Flames move the edge of its round clouds.
  At dusk and night the exposure is raised for the dark ground. Fire and flashes are not raised with it.
- **Motion.** A third texture stores where each point of a frame moves next. The
  shader shifts two neighboring frames along it, so 24 frames look fluid for seconds.
- **Variety.** There are three fireballs, three columns of smoke, three fountains and
  two rings. Each effect picks a variant, an angle, a mirrored picture and a size from
  its own identity. Three equal hits side by side look different.
- **Ground.** Rings lie on the terrain and fade at things that stand on it.
- **Memory.** 12 MiB in graphics memory, 3 MiB when **Texture quality** is Low. The
  particle renderer owns the sheet separately from prepared match assets, so its GPU
  residency is outside their limit. All three sheets still count toward the full
  compiled gameplay texture catalog's existing 56 MiB budget.

Without the sheet, explosions use the simple meshes of the fallback.

### The brightest moment

A flash lasts at most .18 seconds, is torn at its edge and cools towards it. From .1 seconds after
the start, at most 15 % of the burning pixels may be white, and bright and darker parts
have to differ. `ExplosionBrightnessTests` checks that for five explosions at 120 m in all four daylights,
with glow. Set `FORGELINE_EXPLOSION_OUTPUT` to a folder to get all its pictures at 40, 120 and 420 m.

- [Before and after, at .1, .2 and .5 seconds in four daylights](evidence/layered-explosions/brightest-moment.jpg)
- [The same in `BattleVillage` at 120 m, .2 seconds after the start](evidence/layered-explosions/brightest-moment-battle.jpg)

The change that keeps the flames visible costs no measurable graphics time. `BattleStress` in Medium at 1920 x 1080 on
the reference machine, three runs each with commit `66826a72` before and `0181c201` after the change, taken in turns.
Median of the three runs, p50 / p95 of the graphics time in ms:

| | 40 m | 120 m | 420 m | 1,000 m |
| --- | ---: | ---: | ---: | ---: |
| Clear day, before | 4.04 / 4.45 | 4.00 / 4.37 | 2.73 / 2.81 | 2.56 / 2.79 |
| Clear day, after | 4.08 / 4.46 | 3.59 / 3.90 | 2.76 / 3.07 | 2.55 / 2.72 |
| Night, before | 5.00 / 5.48 | 4.78 / 5.56 | 2.88 / 3.17 | 2.59 / 2.89 |
| Night, after | 5.09 / 6.30 | 4.82 / 5.35 | 2.97 / 3.37 | 2.53 / 2.75 |

The p50 rises by at most 3 %. Two runs of the same commit differ by up to 0.8 ms, so smaller effects cannot be seen. The
p95 at night and 40 m is the only value that stands out; its single runs overlap (4.68 to 6.15 before, 5.85 to 6.68 after).

### Camera shake

Artillery hits, vehicle, ammunition and building losses jolt the picture for .4 to .9
seconds, by at most .45 % of the camera distance. The jolt gets weaker with the
distance to the middle of the picture. It comes from visible effects alone and never
moves the controls: selection and orders use the camera without it. **Reduced motion**
turns it off.

Earth, dust and debris clouds take half of their color from the terrain material
below and half from soil, lit by the scene light. Thrown-up earth is darker than the
ground and settled dust lighter. The ground is sampled once per effect, and again
when a moving source has gone four meters.

Clouds from artillery upward, wreck smoke and building smoke darken the ground with
one soft disc. It follows the terrain normal and lies on the side away from the sun.
It is a billboard in the same draw, so it needs no shadow map and no extra pass.

Bursts stay published until their last layer ends. If particles are disabled or
unavailable, the mesh fallback keeps its original short lifetime. All positions pass
the same visibility checks as before, on every tick.

| Budget | Low | Medium | High |
| --- | ---: | ---: | ---: |
| Particles | 16,384 | 65,536 | 131,072 |
| Summed quad area without smoke | 0.5 frames | 1 frame | 2 frames |
| Smoke and dust in addition | 1 frame | 1 frame | 1 frame |

Smoke and dust never lose a cloud to these limits. Where they would fill too much, fewer
and denser particles stand for all of them, see [Dense smoke](adr/DenseSmoke.md). Low halves
the count of every layer and leaves out sparks, shock rings and trails.
A building loss uses 27 particles over its lifetime on Medium, a vehicle loss 17, an
artillery hit 51, most of them small clods. `EffectsBarrage` starts 256 building losses at
once and stays inside these limits; frame time on the reference machine has not been
measured for this version.

Captures, drawn by the software adapter with the particle counts of Low. In the comparisons,
the upper picture shows the state before. From left to right: tank gun, artillery, vehicle,
ammunition, building.

- [All classes at 120 m after 0.2 and 0.9 seconds](evidence/layered-explosions/sheet-120m.jpg)
- [All classes at 420 m after 0.2, 0.9 and 2.5 seconds](evidence/layered-explosions/sheet-420m.jpg)
- [Three vehicle losses side by side, after 0.5 seconds on the right and 1.4 seconds on the left](evidence/layered-explosions/sheet-variety.jpg)
- [`EffectsBarrage`](evidence/layered-explosions/sheet-barrage.jpg): the area budget leaves the explosions in the middle of the picture and drops the rest

## Implemented refinement

Light and industrial smoke uses slow upward drift and a 2.8-second cycle; wreck
and building smoke rises for 6 and 8 seconds and leans with a light breeze. Dust uses a low radial
spread; sparks use a 0.45-second gravity arc and faster opacity decay. Heavy
muzzles use a 0.15-second cone aligned to visible aim. Blast size grows to
twice its admitted radius while hot color transitions to soot. Fire uses
a staggered 1.2-second upward cycle. All velocities are normalized before
applying the declared speed, so conservative reach estimates bound motion.
Existing curl and maximum twofold size growth remain included in fill limits.

The muzzle socket applies cannon elevation about gun_pivot and turret yaw
about the catalog pivot before the body transform. A shot starts at the
unrecoiled position; existing mechanical recoil follows the same visible shot.
Moving vehicle dust reuses contiguous mechanical history and is rooted on
sampled terrain. Idle entities and teleport discontinuities produce no dust.
This is a ground-dust presentation policy, not a terrain wetness simulation.

The existing synthetic density baseline exposed bright mesh fallback under
fill saturation. Explosion/spark material emission multipliers are reduced
from 1.2 to 0.35/0.45 without changing atlas IDs, UVs, resolution or bindings.
Per-visual particle populations supplement existing rejection, fallback,
coverage, memory, CPU and completed-fence GPU counters.

Repeated extraction of a tick cannot emit combat events twice. Rewind/session
changes clear transient extraction history and particle time. Persisting pool
entries recheck terrain visibility, including both tracer endpoints. Visible
impact positions cannot reveal hidden target classes or hidden shooter socket
transforms. These filters do not change combat, intelligence or replay data.

## Qualification at 51219a4 (0.1.343)

Release compilation completed with zero warnings/errors. Focused presentation
VFX checks (27), D3D12 WARP depth/lifetime checks (3), project-reference checks
(42), semantic version validation, clean asset compilation and map qualification
passed. The 80,000-tick bounded headless match ended naturally at tick 42,922
with a winner and no pending commands; this is correctness evidence, not a
performance baseline. Runtime content remains 341 assets (158 meshes, 56
textures, 127 materials), 56,773,887 bytes in total.

Hardware measurements used an NVIDIA RTX PRO 5000 Blackwell Laptop GPU,
driver 32.0.15.9653. The isolated particle benchmark uses 256 effects,
1280x720, FP16/ACES exposure 1.15, VSync off, 64 warmup and 512 measured
frames. Distances are 120/420/1000. Before/after particle GPU milliseconds were
0.068/0.098, 0.383/0.258 and 0.234/0.308; whole-frame GPU milliseconds were
1.506/1.524, 1.453/1.212 and 0.989/1.258. After CPU means were
5.572/3.142/3.615 ms and p99 17.594/9.542/9.588 ms. These mixed results do
not establish a general speedup. Particle buffer accounting stays 393,228
bytes. After particle counts were 120/2048/1024 and fallback counts 247/34/0.
The saturated near-distance mesh fallback remains too bright in before/after
images; reducing material emission alone does not resolve that visual limit.

Native 1920x1080 captures cover BattlefieldCombat and DamageDestruction,
Low/Medium/High, all three reference distances, 8 warmup/32 measured frames
and two repeats. Seventeen of 18 captures were pixel-stable. BattlefieldCombat
High CloseTactical differed in six color channels (maximum delta 25), so the
matrix reports structural failure. The cause has not been isolated. Fixture
particle fallbacks were zero. WARP BattlefieldCombat Low NormalGameplay at
640x360 passed separately. Fixed 0.2-second states do not qualify the
0.15-second muzzle phase, sustained animation, natural high-event replay,
or terrain intersection during motion.

The 1,000-instance windowed smoke completed (1600x900, 8.0 FPS,
124.873 ms CPU/6.442 ms GPU, zero binding failures). This is not a 60 FPS
qualification. A separate 5120x2160 borderless run rendered frames but did
not finish within 60 seconds and was terminated; borderless acceptance
remains open. The hardware debug layer was unavailable and real device-loss
recovery was not exercised. WARP resource-lifetime tests are narrower evidence.

Local evidence is under artifacts/vfx-{before,after,assets,map,match,window}.json,
artifacts/vfx-native/manifest.json and artifacts/mechanical-logs/vfx-*.log.
These generated files are not shipped assets. PR acceptance remains blocked
on the repeated-capture mismatch, saturated fallback appearance and missing
motion/borderless qualification. Compilation and bounded-storage tests must
not be substituted for those visual gates.
