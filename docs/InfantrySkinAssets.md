# Infantry skeletal assets

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

Rifle squads and combat engineers consist of four modelled soldiers each. Their editable Blender masters are in `assets/source/units/directorate/authoring/infantry`. All three detail levels reference `skin.directorate.*` assets and share the thirteen `animation.directorate.*` clips of their role. Each squad remains one simulation entity. Footprint, selection, collision and all gameplay values are the same as before.

## The soldiers

| Role | Weapon | Recognised by |
| --- | --- | --- |
| Squad leader | Carbine | Radio with antenna on the backpack, goggles on the helmet |
| Machine gunner | Belt-fed machine gun | Ammunition box, large belt pouches |
| Rifleman | Assault rifle | Magazine pouches, light pack with bedroll |
| Rifleman with launcher | Assault rifle | Launcher tube across the back |
| Combat engineer | Carbine or rifle | Goggles over the eyes, tool pack with shovel and bolt cutter |

The masters also contain a mortar. No unit uses it yet.

| Per squad | Near | Middle | Far |
| --- | ---: | ---: | ---: |
| Rifle squad, triangles | 17,120 | 4,272 | 1,310 |
| Combat engineers, triangles | 17,384 | 4,480 | 1,340 |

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

Compiler 1.15.0 supports the bounded optional skin subset described in [the decision](adr/BoundedInfantrySkinning.md). Each figure has pelvis, spine, neck, head, left/right upper arms, forearms, hands, thighs, shins and feet, and a joint for its weapon. Four figures share one armature with 68 joints. Joint TR uses metre coordinates and unit scale. glTF inverse binds must be finite, invertible and match the rest hierarchy; weights must be nonnegative and sum to one, with at most four influences. Float `WEIGHTS_0` and unsigned byte/short `JOINTS_0` are supported. Morphs, sparse/normalized accessors, second influence sets, non-unit scale animation, required extensions and retargeting are rejected. Constant unit-scale channels exported by Blender are validated then omitted.

Skin container type 6 carries an independent version-2 bounded payload including bind geometry, joint hierarchy, inverse binds, weights and sockets. Mesh payload version 2 remains unchanged. Existing rigid Animation version 1 remains byte-compatible; skeletal Animation version 2 adds the complete bind-rig SHA-256 signature before the common clip data. A clip selects one named action from the source GLB through `skeletalAnimation: true` and `animationClip`. References participate in normal dependency hashing, incremental builds, sealing and source-less validation. Rebuild/reinstall a complete matching catalog/player when a version or dependency fails; the player never compiles sources.

The reader limits each skin to 72 joints, 32768 vertices, 98304 indices, 32 sockets and 8 MiB payload/source input. Clips allow 96 nodes, 160 resulting TR channels, 1024 keys/channel, 8192 total keys and 120 seconds; the raw skeletal source allows 240 channels including discarded unit-scale keys. The rigid subset retains 32 nodes/64 channels. Conservative swept bounds cover interpolated rotations and weighted positions within two model metres. Render culling expands for skeletal poses without changing collision or selection bounds.

## Gameplay mapping and rendering

Completed-tick snapshots copy movement speed, target, reload timing, accepted shot events, visible hit events, actual suppression and wreck lifecycle. Idle, walk, run, aim, suppression, cover, pinned and crouch walk loop. Fire, crouch fire, hit, reload and death have bounded phases. Existing event visibility gates prevent hidden events from selecting actions. A cosmetic source-entity identity links a newly generated wreck to its destruction event without depending on the impact position or changing wreck behavior. Death lasts one second before the static mesh of the equipment left behind resumes. Old/revealed wrecks do not replay death. Session changes, discontinuous ticks, hidden/reappearing units and generation changes reset visual history. Repeated completed ticks freeze poses. No wall-clock value drives gameplay.

CPU skinning uses the existing channel sampler and instanced renderer. A shared `(mesh, action, 24 Hz phase, detail)` key produces one deformed vertex upload for all matching squads. Existing material/index resources and shadow/color pose buffers are shared. Each fence-owned frame slot retains at most twenty-four variants and 24 MiB GPU upload vertices per detail level; at most four slots are accepted. Overflow follows the [limits](#limits) below. Renderer skin CPU resources are session-cached at most eight assets/32 MiB payload, alongside the existing 128-clip/16 MiB cache. CPU vertex scratch is bounded by those upload pools; two 72-matrix stack spans serve evaluation. Deformation and sampling allocate no managed memory after storage is supplied. The separate shot-socket reader caches at most eight bounded skins and fire clips; the two production roles reuse their immutable CPU skin data without per-entity resource creation. Resource and submission diagnostics expose renderer skin bytes, evaluated poses and fallback counts.

The detail levels change at 90 and 28 pixels on screen with hysteresis. All of them have the same joints and play the same clips, so what a squad does stays readable at every playing distance. Below about 19 pixels the poses fade through three weights into the standing figures, and below 13 pixels a squad stands still. The `weapon_muzzle` socket sits at the tip of the first soldier's barrel and follows the weapon joint at the completed-tick fire pose, so the flash leaves the visible barrel. Authoritative hit trajectories remain independent. The clips keep the hands on the weapon and the feet on the ground when they are authored. At runtime there is no foot IK, individual cover position, ragdoll or per-soldier controller.

### Postures

A squad shows its state by how low it keeps. No symbol is needed to tell the states apart.

| State | Standing still | Moving | Firing |
| --- | --- | --- | --- |
| Normal | Upright: idle, aim, reload | Walk, run | Upright |
| In cover | Kneels with the head up (`cover`) | Walk, run | Kneels (`crouch_fire`) |
| Suppressed | Kneels, bent low over the weapon (`suppression`) | Bent over with short steps (`crouch_walk`) | Kneels (`crouch_fire`) |
| Pinned | Lies flat (`pinned`) | Cannot move | Cannot fire |

The posture comes from the suppression level and the [cover area](CoverAndVisualOcclusion.md#infantry-cover-rule) at the squad's position in the completed tick. While a squad keeps low, hits and reloading do not make it stand up. The four figures of a squad move out of step.

[The pictures of all actions](#the-soldiers) show each posture.

Changes between actions take a quarter of a second. During that time each joint moves from the frozen old pose to the new one in three steps. Shots, hits and deaths show at once.

### Limits

Each detail level has its own store with four frame slots. A slot holds at most 24 different poses and 24 MiB. The first twelve poses of a frame go to the squads as they come. After that a squad gets a new pose only if its action is not drawn yet. Otherwise it shares the closest drawn phase of the same action. When all poses are in use, it shares a pose of another action that is equally low. Only if there is none does it show the static mesh.

`SkinFrameCacheBenchmarks` measures one frame with 200 visible squads of both roles. The values come from a Linux container without a GPU, so they cover only the CPU work.

| Scene | New poses | Time | Upload memory per slot |
| --- | --- | --- | --- |
| All squads walk in step | 2 | 1.3 ms | 2.0 MB |
| Every squad has its own action, phase and change | 24 | 11.8 ms | 24.1 MB |

The numbers are for the near detail level, which only squads close to the camera use. One pose of it takes 0.49 ms. The middle level has less than a third of the vertices and the far level about a ninth, and the cost falls with them. The clips have 24 steps per second, so at higher frame rates most frames reuse the poses of the last one.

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
dotnet test --project tests/ForgeLine.Presentation.Tests/ForgeLine.Presentation.Tests.csproj -c Release --no-build -- --filter-class ForgeLine.Presentation.Tests.InfantryAnimationTests ForgeLine.Presentation.Tests.InfantrySkinRendererTests --parallel none
./build/Prepare-InfantrySkinQualification.ps1 -OutputRoot artifacts/infantry-review
```

The preparation produces identical bind geometry/materials with optional skin playback enabled/disabled in isolated source-less catalogs. Capture `InfantrySkinning` and `InfantrySkinningEngineer` for the thirteen actions, and `InfantrySkinningRepeated` for 1000 squads/4000 figures. `-MechanicalSeconds .375` selects a fixed bounded phase and enters capture identity. Use close/normal/strategic views and the unchanged performance comparison gate; commit and rebuild first. Fixed pose references do not prove smooth live motion or human acceptance. Package only compiled assets through the normal publisher; Blender and source assets never ship. See [qualification](InfantrySkinQualification.md) for measured status.
