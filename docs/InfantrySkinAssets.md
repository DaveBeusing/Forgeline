# Infantry skeletal assets

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

Rifle squads, combat engineers and assault squads consist of four modelled soldiers each, machine gun teams, mortar teams and drone teams of three, anti-tank, recon, marksman and air-defence teams of two. A field medic is alone. Their editable Blender masters are in `assets/source/units/directorate/authoring/infantry`. All three detail levels reference `skin.directorate.*` assets and share the 38 `animation.directorate.*` clips of their role. Each squad remains one simulation entity. Footprint, collision and all gameplay values are the same as before.

## The soldiers

| Role | Weapon | Recognised by |
| --- | --- | --- |
| Squad leader | Carbine | Radio with antenna on the backpack, goggles on the helmet |
| Machine gunner | Belt-fed machine gun | Ammunition box, large belt pouches |
| Rifleman | Assault rifle | Magazine pouches, light pack with bedroll |
| Rifleman with launcher | Assault rifle | Launcher tube across the back |
| Combat engineer | Carbine or rifle | Goggles over the eyes, tool pack with shovel and bolt cutter |
| Loader of the machine gun team | Carbine | Two ammunition boxes across the back |
| Gunner of the anti-tank team | Carbine, slung while he aims | Thick launch tube with a large sight, on the back or on the shoulder |
| Loader of the anti-tank team | Carbine | Two sealed missiles across the back |
| Gunner of the mortar team | Carbine, slung while the mortar is set up | Mortar with base plate and two legs, on the back or on the ground before him |
| Loader of the mortar team | Carbine | Three mortar bombs across the back |
| Observer of the recon team | Carbine with a telescope and a silencer | Soft wide hat, ragged cape over the back |
| Signaller of the recon team | Carbine | Soft wide hat, radio with a long antenna |
| Marksman | Long rifle with a large telescope and a folded bipod | Ragged hood with a patch in the colour of the team, ragged cape over the back |
| Spotter of the marksman team | Carbine | Telescope on three folded legs across the back, low pack |
| Gunner of the air-defence team | Carbine, slung while he aims | Long thin tube with a flat aerial and a battery below it, on the back or pointed at the sky |
| Loader of the air-defence team | Carbine | Three thin tubes with missiles across the back |
| Leader of the assault squad | Submachine gun | Visor over the face, thick plates, radio with antenna |
| Assault soldier | Submachine gun | Visor, thick plates, grenades across the chest, charge on a flat pack |
| Assault soldier with a pole charge | Submachine gun | The same armour, a charge on a pole above the helmet |
| Pilot of the drone team | Carbine | Screen before the eyes, controls at the chest, radio with a square antenna |
| Carrier of the drone team, twice | Carbine | Two attack drones and a battery case on a carrying frame |
| Field medic | Case with a handle, no weapon | Tall pack with a pale cross on its back and top |
| Wounded soldier | Assault rifle on the chest | Lies on the back. Belongs to the mesh of the medic and is only shown while the medic works |

| Per squad | Near | Middle | Far |
| --- | ---: | ---: | ---: |
| Rifle squad, triangles | 17,120 | 4,272 | 1,310 |
| Combat engineers, triangles | 17,384 | 4,480 | 1,340 |
| Machine gun team, triangles | 12,640 | 3,180 | 978 |
| Anti-tank team, triangles | 8,752 | 2,348 | 712 |
| Mortar team, triangles | 13,184 | 3,438 | 1,092 |
| Recon team, triangles | 8,368 | 2,312 | 754 |
| Marksman team, triangles | 8,564 | 2,384 | 749 |
| Air-defence team, triangles | 8,828 | 2,432 | 720 |
| Assault squad, triangles | 17,816 | 4,500 | 1,488 |
| Drone team, triangles | 13,764 | 3,892 | 1,270 |
| Field medic with the wounded soldier, triangles | 8,088 | 2,080 | 640 |

`infantry_shapes.py` builds the bodies, the equipment and the weapons, `infantry_poses.py` the actions, `infantry_textures.py` the painted atlas, and `infantry_models.py` turns them into Blender files. Everything is original. There are no real insignia.

![The same squads before and now, at 40 m](evidence/infantry-models/before-after-40m.jpg)

![All actions of the rifle squad in the near, middle and far detail level](evidence/infantry-models/actions-rifle-squad.jpg)

![All actions of the combat engineers in the near, middle and far detail level](evidence/infantry-models/actions-combat-engineers.jpg)

### Uniforms and team color

All soldiers share one 1024-pixel atlas with one color map per camouflage and common normal and roughness maps of 512 pixels.

| Colors | Material |
| --- | --- |
| Temperate | `material.directorate.unit.rifle_squad` |
| Winter | `material.directorate.unit.infantry.winter` |
| Desert | `material.directorate.unit.infantry.desert` |

`SimpleInstanceRenderer.Camouflage` selects the set. All maps have a temperate climate today, so the game uses the first one.

The helmet band and the shoulder patches wear the color of the side. The material says `"teamColor": true`, and the alpha of its color map is the share of the own color: 1 keeps the painted color, 0 takes the color of the team. Such a material is always opaque. The own and the enemy color come from the display settings, so the palettes for color-blind players work here too. They also show when highlights are turned off. Wrecks and units without an owner are grey.

An armband is less than a pixel wide from far away. Between 50 and 110 m the whole figure therefore leans slightly towards the color of its side.

![The same squads before and now at the normal height of the camera, about 120 m, enlarged three times](evidence/infantry-models/before-after-120m.jpg)

## Rig and compiler

Compiler 1.16.0 supports the bounded optional skin subset described in [the decision](adr/BoundedInfantrySkinning.md). Each figure has pelvis, spine, neck, head, left/right upper arms, forearms, hands, thighs, shins and feet, and a joint for its weapon. The soldier with the launcher has one more for the tube. Four figures share one armature with 69 joints, the engineers with 68. Joint TR uses metre coordinates and unit scale. glTF inverse binds must be finite, invertible and match the rest hierarchy; weights must be nonnegative and sum to one, with at most four influences. Float `WEIGHTS_0` and unsigned byte/short `JOINTS_0` are supported. Morphs, sparse/normalized accessors, second influence sets, non-unit scale animation, required extensions and retargeting are rejected. Constant unit-scale channels exported by Blender are validated then omitted.

Skin container type 6 carries an independent version-2 bounded payload including bind geometry, joint hierarchy, inverse binds, weights and sockets. Mesh payload version 2 remains unchanged. Existing rigid Animation version 1 remains byte-compatible; skeletal Animation version 2 adds the complete bind-rig SHA-256 signature before the common clip data. A clip selects one named action from the source GLB through `skeletalAnimation: true` and `animationClip`. References participate in normal dependency hashing, incremental builds, sealing and source-less validation. Rebuild/reinstall a complete matching catalog/player when a version or dependency fails; the player never compiles sources.

The reader limits each skin to 72 joints, 32768 vertices, 98304 indices, 32 sockets and 8 MiB payload/source input. Clips allow 96 nodes, 160 resulting TR channels, 1024 keys/channel, 8192 total keys and 120 seconds; the raw skeletal source allows 240 channels including discarded unit-scale keys. The rigid subset retains 32 nodes/64 channels. Conservative swept bounds cover interpolated rotations and weighted positions within two model metres. Render culling expands for skeletal poses without changing collision or selection bounds.

## Gameplay mapping and rendering

Completed-tick snapshots copy movement speed, target, reload timing, accepted shot events, visible hit events, actual suppression and wreck lifecycle. Fire, crouch fire, hit, reload, death and the actions of waiting soldiers run once, everything else repeats. Existing event visibility gates prevent hidden events from selecting actions. A cosmetic source-entity identity links a newly generated wreck to its destruction event without depending on the impact position or changing wreck behavior. Death lasts one second before the static mesh of the equipment left behind resumes. Old/revealed wrecks do not replay death. Session changes, discontinuous ticks, hidden/reappearing units and generation changes reset visual history. Repeated completed ticks freeze poses. No wall-clock value drives gameplay.

The graphics card moves the vertices. For every picture the processor only works out the joints of the visible squads, 68 or 69 matrices of 48 bytes each, and sends them once. Color, shadows, outlines and motion vectors all read the same joints, so they can never show different poses. `SoldierPoses` fills them:

1. Every clip is sampled once when it is loaded, 24 poses per second. A frame only mixes two neighbouring poses. Clips in which a joint turns very fast keep up to eight times as many poses, because mixed matrices would shrink on the way.
2. Every soldier has his own place in a loop and starts and ends a change of action a little earlier or later than his neighbours. Both follow from the identity of the squad, so the same squad always moves the same way. The first soldier keeps the time of the squad in single actions, so that the shot that everybody sees and hears stays in time.
3. The time comes from the completed tick. A paused game shows the same pose in every picture.

![A thousand walking squads before and now, at 40 m. Before, all squads of a role showed the same pose.](evidence/infantry-skinning/before-after-40m.jpg)

The same formation [at 120 m](evidence/infantry-skinning/before-after-120m.jpg), enlarged three times, and [at 420 m](evidence/infantry-skinning/before-after-420m.jpg), enlarged six times.

`Posing.hlsli` is the only place in the shaders that moves soldiers. The five pipelines that draw them are the usual ones, compiled with `POSED`. The mesh keeps its vertices, and a second stream adds joints and weights with 8 bytes per vertex. Weights have 8 bits and add up to 255. Skins on the processor stay within the limits of 36 assets and 48 MiB, clips within 448 clips and 32 MiB. One kind of squad has three skins and 38 clips with about 5 MiB. The shot-socket reader still caches at most eight skins and fire clips. Diagnostics report posed squads, squads that stand still because of the limit, and the bytes of the joints.

The detail levels change at 90 and 28 pixels on screen with hysteresis. All of them have the same joints and play the same clips, so what a squad does stays readable at every playing distance. The far level uses 12 poses per second. Squads move down to 3 pixels, which is further away than the normal camera ever gets, and fade into the standing figures just before that. The `weapon_muzzle` socket sits at the tip of the first soldier's barrel and follows the weapon joint at the completed-tick fire pose, so the flash leaves the visible barrel. Authoritative hit trajectories remain independent. The clips keep the hands on the weapon and the feet on the ground when they are authored. At runtime only [changes of posture](#movement) place feet anew. Where each soldier stands follows from the [formation](#formation-and-losses). There is no ragdoll.

### Postures

A squad shows its state by how low it keeps. No symbol is needed to tell the states apart.

| State | Standing still | Moving | Firing |
| --- | --- | --- | --- |
| Normal | Upright: idle, aim, reload. [In a firefight](#fighting-and-falling) some kneel or lie | Walk, run, sprint, steps to a side or back | Upright |
| In cover | Kneels with the head up (`cover`, `crouch_reload`) | Walk, run | Kneels (`crouch_fire`) |
| Suppressed | Kneels, bent low over the weapon (`suppression`) | Bent over with short steps (`crouch_walk`), faster `crouch_run` | Kneels (`crouch_fire`) |
| Pinned | Lies flat (`pinned`, `prone_reload`) | Crawls (`crawl`) | Cannot fire |

The posture comes from the suppression level and the [cover area](CoverAndVisualOcclusion.md#infantry-cover-rule) at the squad's position in the completed tick. While a squad keeps low, hits do not make it stand up, and it reloads as low as it is. The four figures of a squad move out of step.

[The pictures of all actions](#the-soldiers) show each posture.

### Formation and losses

The simulation knows one position, one direction and one health value per squad. `SquadMovement` leads every soldier to his own place around it. Nothing of this reaches the simulation, saves or the network.

![A village before and now: a squad on the street, one behind a house, one in a trench, and one that has just lost two soldiers](evidence/squad-formations/before-after.jpg)

| Where the squad is | How it stands |
| --- | --- |
| Open ground | Wedge with the leader in front, waiting soldiers watch all sides |
| Moves along a road | Two staggered files on both sides of the middle |
| Stands behind a wall or next to a finished building | One line along it |
| Stands in a trench | One line along the trench |
| Moves while suppressed | One pair moves while the other covers it, in turns of 1.8 seconds |

- **Ways:** a soldier walks to his place himself with the [steps](#movement) that fit his own speed and direction. Nobody goes further than 4 m from the middle of the squad, and nobody enters a building or a rock. `SquadSurroundings` holds the roads, rocks, houses, finished buildings and trenches of the map in cells, so a squad only looks at what is near. It knows the real walls of a house that stands at an angle, and forgets a house that has collapsed. Parked cars, fences and lamps have no collision in the simulation, so soldiers do not avoid them either.
- **Losses:** the number of soldiers standing always follows the health of the squad: 4 above 75 %, 3 above 50 %, 2 above 25 %, otherwise 1. It is worked out from the current health in every tick, so it is right after loading too. A lost soldier [falls where he stood](#fighting-and-falling). The leader falls last.
- **Reinforcement:** when a squad is healed, the missing soldiers come up from behind.
- **Selection:** a click on any visible soldier selects the squad, and so does a selection box that touches one. Fallen soldiers cannot be selected and do not show up on the minimap.

`SquadFormationTests` and `SquadLossesTests` check these rules. The reference scene `SquadFormations` shows them in a village of a real match.

### Fighting and falling

![The same eight squads before and now, at 40 m. In the back: against infantry, against a vehicle, reloading, engineers. In front: setting off, hit by bullets, in the middle of an explosion, and after it.](evidence/combat-animations/before-after-40m.jpg)

A squad that stands and has a target takes its fighting positions. It keeps them for 4 seconds after the last target is gone.

| Soldier | In the open | Along a wall or in a trench |
| --- | --- | --- |
| Squad leader | Stands | Stands, or kneels in cover |
| Machine gunner | Lies behind his gun | Kneels |
| Rifleman, second engineer | Kneels | Kneels |
| Rifleman with launcher | Stands. Against vehicles and buildings he kneels with the tube on his shoulder | The same, or kneels in cover |

Whoever lies gets up before he walks. When a squad sets off without an enemy, its leader waves the others on. The launcher only aims. The simulation gives a rifle squad one weapon, so the picture shows no shot that did not happen.

`SquadHit` works out from the events of the tick what pushed a squad:

| Hit | What is known | Who staggers | How the lost fall |
| --- | --- | --- | --- |
| Bullet, shooter in sight | Direction of the shot | One soldier, sometimes two | With the bullet: ahead, back, to the left or to the right |
| Bullet, shooter hidden | Nothing | The same | The neutral fall `death` |
| Artillery | Place of the explosion, if the player sees it | All | Thrown away from it |
| Tank shell, shooter in sight | Place of the explosion | All | Thrown away from it |
| Tank shell, shooter hidden | Only that it exploded | All | Thrown away from the middle of the squad |

- **Hidden shooters:** a shell bursts on the side from which it comes, so its place is only used when the shooter is in sight. `CombatReactionTests` fires from eight hidden directions and demands exactly the same picture for all of them.
- **Direction:** a clip exists for every quarter, and for explosions for both halves. The soldier turns by the rest of the angle while he falls. A wall behind him turns the flight into a simple fall.
- **Slopes:** a falling body tilts until it lies flat on the ground between its feet and its head. On a slope of 30° it touches the ground exactly as it does on level ground.
- **How long they stay:** 45 seconds, then they sink into the ground within 2 seconds. This is true for single losses and for destroyed squads, whose equipment remains as before. No more than 200 lie on the map. From 180 on, the oldest make room.

![The new actions, four pictures each](evidence/combat-animations/new-actions.jpg)

The setting **Fallen soldiers** or `FORGELINE_FALLEN_SOLDIERS=false` lets them disappear as soon as they have fallen. It is off in the Low preset. The reference scene `InfantryCombat` shows the picture above.

### Movement

`InfantryGaits` chooses the steps from the measured movement of the squad, and `InfantryAnimationState` adds what else it does.

| Steps | When | Metres per cycle |
| --- | --- | ---: |
| Walk | Up to 2.4 m/s | 1.33 |
| Run | From 2.4 m/s | 2.61 |
| Sprint | From 5.2 m/s | 4.15 |
| Step to a side | Moves more than 50° away from where it looks | 0.63 |
| Step back | More than 130° away | 0.90 |
| Turn | A soldier stands and turns faster than 17° per second | 69° per cycle |
| Crouched walk, run | Suppressed, run from 1.7 m/s | 1.03, 2.00 |
| Crawl | Pinned | 0.67 |

- **Feet:** a clip plays as fast as the squad moves, so a standing foot stays in its place. `GAITS` in `infantry_poses.py` and `InfantryGaits` hold the same numbers. The foot rolls over the tip of the shoe without slipping. `InfantryStepTests` follows every vertex of the soles through whole cycles: each one moves less than 2 cm on the ground per step.
- **Steps between two actions:** a new action starts from the old one and takes 0.25 to 0.8 seconds. Between two ways of walking the step goes on where it was. When a standing or kneeling squad changes its posture, one foot after the other is lifted to its new place and the knee bends to fit. The way between standing and lying leads over the knees.
- **Arms:** walking and running squads aim, fire and reload with the upper body while their legs keep walking.
- **Leaning:** the upper bodies lean into acceleration, braking and curves, by at most 9°. On a slope every soldier stands upright with his feet on his own piece of ground.
- **Waiting:** now and then a soldier checks his weapon, uses the radio or takes a knee and looks around. Each does so at his own moments.

![Changes between postures, eight pictures each](evidence/infantry-movement/transitions-postures.jpg)

![Changes between ways of moving, eight pictures each](evidence/infantry-movement/transitions-movement.jpg)

![Actions for moving and waiting](evidence/infantry-movement/new-actions.jpg)

![The first 24 actions in the game, at 24 m](evidence/infantry-movement/all-actions.jpg)

Shots, hits and deaths show at once. All of this is only a picture: it never moves a squad, and a body stays within 0.4 m of the place that the simulation knows.

The setting **Soldier movement** or `FORGELINE_SOLDIER_MOTION=false` turns off the lifted feet, leaning and the actions while waiting, and shows 12 poses per second. It is off in the Low preset.

### Limits

Up to 400 squads, that is 1,600 soldiers, move at the same time. If more are visible, the smallest ones on screen stand still. Squads that only cast a shadow into the picture count last.

`SoldierPosesBenchmarks` measures the joints of one frame with 400 squads of both roles, each soldier in his own step. The values come from a Linux container with four cores, so they cover only the work of the processor.

| Scene | One thread | Four threads | Joints per frame |
| --- | --- | --- | --- |
| All actions side by side | 0.58 ms | 0.25 ms | 1.3 MB |
| Every squad is just changing its action | 4.61 ms | 1.39 ms | 1.3 MB |
| All actions, soldier movement off | 0.35 ms | 0.16 ms | 1.3 MB |
| Every squad is changing, soldier movement off | 3.44 ms | 0.90 ms | 1.3 MB |

Places of their own for all soldiers add up to 0.1 ms per frame. `SquadMovementBenchmarks` measures how the places are found: 0.7 ms per simulation step for 400 squads behind walls, 1.2 ms if all of them march. This happens on the thread that prepares the picture, beside the simulation. 200 fallen soldiers, each on his own slope, add about 0.1 ms with four threads and 0.2 to 0.3 ms with one. They come on top of the 400 squads.

Before, the processor moved every vertex. It could show 24 different poses, and 200 squads took up to 11.8 ms and 24 MB of uploads. With temporal antialiasing the joints of the last picture are sent as well, which doubles the upload.

## Author, edit and qualify

```powershell
./tools/blender/Invoke-Blender.ps1 -Action Script -Script tools/blender/infantry_models.py -InputRoot assets/source -OutputRoot artifacts/infantry-export
./tools/blender/Test-BlenderInfantry.ps1 -OutputRoot artifacts/infantry-authoring
./build/Build-RuntimeAssets.ps1 -Mode development
```

The first command opens the saved masters and exports every runtime source, so changes made by hand in Blender reach the game. Copy the files into `assets/source/units/directorate/authoring/infantry` afterwards. With `-ScriptArguments '--rebuild'` it builds the masters again from the three Python modules and overwrites changes made by hand. `python tools/blender/infantry_textures.py` paints the atlas again. `python -m unittest discover -s tools/blender/tests -p test_infantry_contract.py` checks triangle budgets, weights, the grip on the weapon, the feet and the loops without Blender.

The authoring gate reopens both masters twice, exports all actions, compares every compiled skin/clip payload to the committed GLB, edits a real key and proves its clip changes, then validates each compiled catalog with its source directory unavailable. `tools/fixtures/infantry-skin/samples.json` contains joint positions straight from the pose functions, so the unit tests compare the playback of the game with a source that never went through Blender.

```powershell
dotnet test --project tests/ForgeLine.Assets.Tests/ForgeLine.Assets.Tests.csproj -c Release --no-build -- --filter-class ForgeLine.Assets.Tests.InfantrySkinPipelineTests ForgeLine.Assets.Tests.RigidClipPipelineTests --parallel none
dotnet test --project tests/ForgeLine.Presentation.Tests/ForgeLine.Presentation.Tests.csproj -c Release --no-build -- --filter-class ForgeLine.Presentation.Tests.InfantryAnimationTests ForgeLine.Presentation.Tests.SoldierPosesTests ForgeLine.Presentation.Tests.InfantryStepTests --parallel none
./build/Prepare-InfantrySkinQualification.ps1 -OutputRoot artifacts/infantry-review
```

The preparation produces identical bind geometry/materials with optional skin playback enabled/disabled in isolated source-less catalogs. Capture `InfantrySkinning` and `InfantrySkinningEngineer` for the 38 actions, and `InfantrySkinningRepeated` for 1000 squads/4000 figures. `-MechanicalSeconds .375` selects a fixed bounded phase and enters capture identity. Use close/normal/strategic views and the unchanged performance comparison gate; commit and rebuild first. Fixed pose references do not prove smooth live motion or human acceptance. Package only compiled assets through the normal publisher; Blender and source assets never ship. See [qualification](InfantrySkinQualification.md) for measured status.
