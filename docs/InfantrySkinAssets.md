# Infantry skeletal assets

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

The two existing Directorate infantry roles use editable four-figure Blender masters in `assets/source/units/directorate/authoring/infantry`. Their LOD0 mesh IDs now reference separate `skin.directorate.*` assets and thirteen `animation.directorate.*` assets per role. LOD1/2, materials, collision, sockets, footprints, selection and gameplay identities retain their existing contracts. Each squad remains one simulation entity.

The [infantry surface refinement](InfantrySurfaceRefinement.md) corrects the saved
masters' reflected atlas V coordinates and packs the existing PBR maps for native
editing. Rig reconstruction converts glTF top-left UVs to Blender bottom-left UVs;
export returns to the original static-source convention. Material placeholders
keep preview images out of bounded GLB skins; canonical material IDs resolve the
shared compiled maps. Geometry, weights, rest rig and all action keys are retained.

## Rig and compiler

Compiler 1.12.0 supports the bounded optional skin subset described in [the decision](adr/BoundedInfantrySkinning.md). Each figure has pelvis, spine, head, left/right upper arms, forearms, thighs and shins. Four figures share one 44-joint armature. Joint TR uses metre coordinates and unit scale. glTF inverse binds must be finite, invertible and match the rest hierarchy; weights must be nonnegative and sum to one, with at most four influences. Float `WEIGHTS_0` and unsigned byte/short `JOINTS_0` are supported. Morphs, sparse/normalized accessors, second influence sets, non-unit scale animation, required extensions and retargeting are rejected. Constant unit-scale channels exported by Blender are validated then omitted.

Skin container type 6 carries an independent version-1 bounded payload including bind geometry, joint hierarchy, inverse binds, weights and sockets. Mesh payload version 2 remains unchanged. Existing rigid Animation version 1 remains byte-compatible; skeletal Animation version 2 adds the complete bind-rig SHA-256 signature before the common clip data. A clip selects one named action from the source GLB through `skeletalAnimation: true` and `animationClip`. References participate in normal dependency hashing, incremental builds, sealing and source-less validation. Rebuild/reinstall a complete matching catalog/player when a version or dependency fails; the player never compiles sources.

The reader limits each skin to 48 joints, 32768 vertices, 98304 indices, 32 sockets and 8 MiB payload/source input. Clips allow 64 nodes, 128 resulting TR channels, 1024 keys/channel, 8192 total keys and 120 seconds; the raw skeletal source allows 192 channels including discarded unit-scale keys. The rigid subset retains 32 nodes/64 channels. Conservative swept bounds cover interpolated rotations and weighted positions within two model metres. Render culling expands for skeletal poses without changing collision or selection bounds.

## Gameplay mapping and rendering

Completed-tick snapshots copy movement speed, target, reload timing, accepted shot events, visible hit events, actual suppression and wreck lifecycle. Idle, walk, run, aim, suppression, cover, pinned and crouch walk loop. Fire, crouch fire, hit, reload and death have bounded phases. Existing event visibility gates prevent hidden events from selecting actions. A cosmetic source-entity identity links a newly generated wreck to its destruction event without depending on the impact position or changing wreck behavior. Death lasts one second before the existing static discarded-equipment mesh resumes. Old/revealed wrecks do not replay death. Session changes, discontinuous ticks, hidden/reappearing units and generation changes reset visual history. Repeated completed ticks freeze poses. No wall-clock value drives gameplay.

CPU skinning uses the existing channel sampler and instanced renderer. A shared `(mesh, action, 24 Hz phase, detail)` key produces one deformed vertex upload for all matching squads. Existing material/index resources and shadow/color pose buffers are shared. Each fence-owned frame slot retains at most twenty-four variants and 16 MiB GPU upload vertices; at most four slots are accepted. Overflow follows the [limits](#limits) below. Renderer skin CPU resources are session-cached at most eight assets/32 MiB payload, alongside the existing 128-clip/16 MiB cache. CPU vertex scratch is bounded by those upload pools; two 48-matrix stack spans serve evaluation. Deformation and sampling allocate no managed memory after storage is supplied. The separate shot-socket reader caches at most eight bounded skins and fire clips; the two production roles reuse their immutable CPU skin data without per-entity resource creation. Resource and submission diagnostics expose renderer skin bytes, evaluated poses and fallback counts.

Detail fades through three weights to bind geometry near the existing 90-pixel projected threshold (LOD1/2 retain the existing 90/28-pixel selection with hysteresis). Squads that keep low stay posed down to 30 pixels, because the reduced meshes only show standing figures. Actual reduced meshes remain static. The `weapon_muzzle` socket follows the right forearm palette at the completed-tick fire pose; authoritative hit trajectories remain independent. There is no foot IK, individual cover position, ragdoll or per-soldier controller.

### Postures

A squad shows its state by how low it keeps. No symbol is needed to tell the states apart.

| State | Standing still | Moving | Firing |
| --- | --- | --- | --- |
| Normal | Upright: idle, aim, reload | Walk, run | Upright |
| In cover | Kneels with the head up (`cover`) | Walk, run | Kneels (`crouch_fire`) |
| Suppressed | Kneels, bent low over the weapon (`suppression`) | Bent over with short steps (`crouch_walk`) | Kneels (`crouch_fire`) |
| Pinned | Lies flat (`pinned`) | Cannot move | Cannot fire |

The posture comes from the suppression level and the [cover area](CoverAndVisualOcclusion.md#infantry-cover-rule) at the squad's position in the completed tick. While a squad keeps low, hits and reloading do not make it stand up. The four figures of a squad move out of step.

![Left from top to bottom: normal, pinned, suppressed, normal and in cover at about 90 m. Right: normal, pinned and in cover up close](evidence/infantry-postures/postures.jpg)

Changes between actions take a quarter of a second. During that time each joint moves from the frozen old pose to the new one in three steps. Shots, hits and deaths show at once.

### Limits

Each of the four frame slots holds at most 24 different poses and 16 MiB. The first twelve poses of a frame go to the squads as they come. After that a squad gets a new pose only if its action is not drawn yet. Otherwise it shares the closest drawn phase of the same action. When all poses are in use, it shares a pose of another action that is equally low. Only if there is none does it show the static mesh.

`SkinFrameCacheBenchmarks` measures one frame with 200 visible squads of both roles. The values come from a Linux container without a GPU, so they cover only the CPU work.

| Scene | New poses | Time | Upload memory per slot |
| --- | --- | --- | --- |
| All squads walk in step | 2 | 0.7 ms | 1.3 MB |
| Every squad has its own action, phase and change | 24 | 8.6 ms | 15.0 MB |

The detailed meshes have 5,120 triangles (rifle squad) and 7,424 triangles (combat engineers), so 200 low squads in view draw at most 1.5 million.

The second row is the most that a frame can cost. The earlier limit of 16 poses took 0.57 ms per pose, now it is 0.36 ms. The clips have 24 steps per second, so at higher frame rates most frames reuse the poses of the last one.

## Author, edit and qualify

```powershell
./tools/blender/Invoke-Blender.ps1 -Action Script -Script tools/blender/infantry_skin.py -InputRoot assets/source -OutputRoot artifacts/infantry-export
./tools/blender/Test-BlenderInfantry.ps1 -OutputRoot artifacts/infantry-authoring
./build/Build-RuntimeAssets.ps1 -Mode development
```

The first command reconstructs rigs from the retained component geometry/recipes. With `-ScriptArguments '--reauthor'` it keeps the saved masters and writes only their actions again from the pose functions in `infantry_skin.py`. The committed `.blend` files own production poses and can be edited directly. The authoring gate reopens both masters twice, exports all actions, compares every compiled skin/clip payload to the committed GLB, edits a real key and proves its clip changes, then validates each compiled catalog with its source directory unavailable. `tools/fixtures/infantry-skin/samples.json` contains evaluated Blender joint reference positions for unit tests. The legacy static recipe exporter preserves a production `skinReference` and cannot overwrite its LOD0 metadata.

```powershell
dotnet test --project tests/ForgeLine.Assets.Tests/ForgeLine.Assets.Tests.csproj -c Release --no-build -- --filter-class ForgeLine.Assets.Tests.InfantrySkinPipelineTests ForgeLine.Assets.Tests.RigidClipPipelineTests --parallel none
dotnet test --project tests/ForgeLine.Presentation.Tests/ForgeLine.Presentation.Tests.csproj -c Release --no-build -- --filter-class ForgeLine.Presentation.Tests.InfantryAnimationTests ForgeLine.Presentation.Tests.InfantrySkinRendererTests --parallel none
./build/Prepare-InfantrySkinQualification.ps1 -OutputRoot artifacts/infantry-review
```

The preparation produces identical bind geometry/materials with optional skin playback enabled/disabled in isolated source-less catalogs. Capture `InfantrySkinning` and `InfantrySkinningEngineer` for the thirteen actions, and `InfantrySkinningRepeated` for 1000 squads/4000 figures. `-MechanicalSeconds .375` selects a fixed bounded phase and enters capture identity. Use close/normal/strategic views and the unchanged performance comparison gate; commit and rebuild first. Fixed pose references do not prove smooth live motion or human acceptance. Package only compiled assets through the normal publisher; Blender and source assets never ship. See [qualification](InfantrySkinQualification.md) for measured status.
