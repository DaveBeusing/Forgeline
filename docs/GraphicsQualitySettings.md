# Graphics quality and display settings

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

The client defaults to Medium. Settings offers Low, Medium, High and Ultra, with independent overrides for implemented features. Selecting a preset clears its overrides while retaining manual exposure, color grading, display, camera and input preferences. `PROFILE` means inherit the selected preset. Simulation and headless execution do not consume these settings.

| Preset | Shadow views | Ambient occlusion | Ground cover | Particles / fill areas | Atmosphere | Surface detail / vegetation motion | Object LOD diameter | Texture detail | Spatial AA |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Low | 1 × 1024 | Disabled | Low | 16384 / 0.5 | Disabled | Disabled | 0.8 | Quarter | Temporal |
| Medium | 3 × 2048 | Low | Medium | 65536 / 1 | Height | Enabled | 1 | Full | Low, 20% |
| High | 4 × 2048 | High | High | 131072 / 2 | Height | Enabled | 1.1 | Full | High, 30% |
| Ultra | 4 × 3072 | Ultra | Ultra | 262144 / 2 | Height | Enabled | 1.25 | Full | Temporal |

From High on, water and puddles also [mirror what the picture shows around them](adr/LightAndReflectionsOfTheSky.md). This has no switch of its own.

**Surface detail** also controls the [fine surfaces, dust and damage](adr/FineSurfaces.md) of units and buildings near the camera. With ambient occlusion from High on come short shadows below wheels, hatches and grass, which the shadow maps are too coarse for.

Low draws the world with 60% of the resolution and puts several pictures together to one of full size. All other presets default to 100%. Ultra has sharper shadows, finer ambient occlusion, more grass up to 520 m and twice as many particles as High.

No preset may cost more than this. The time counts for a large battle in 1920 × 1080, relative to Medium. The memory is what depends on the settings, without models and streamed textures.

| Preset | Graphics time, at most | Measured in software | Graphics memory, at most | Calculated |
| --- | --- | --- | --- | --- |
| Low | 40% | 34% | 100 MB | 79 MB |
| Medium | 100% | 100% | 240 MB | 182 MB |
| High | 130% | 105% | 280 MB | 231 MB |
| Ultra | 190% | 132% | 430 MB | 359 MB |

The times come from a software renderer, one preset after the other. Measurements on real graphics cards are still open. The same battle [in all four presets](evidence/quality-levels/battle.jpg) and [from near](evidence/quality-levels/near.jpg): Low and Medium above, High and Ultra below. The reasons are in [the decision record](adr/QualityLevels.md).

Vegetation motion controls wind animation, not vegetation visibility or gameplay coverage.

<details>
<summary>On this page</summary>

- [Independent controls and persistence](#independent-controls-and-persistence)
- [Applying and reverting](#applying-and-reverting)
- [Capabilities and effective policy](#capabilities-and-effective-policy)
- [Reproduction and measured evidence](#reproduction-and-measured-evidence)
- [World environment integration](#world-environment-integration)

</details>

## Independent controls and persistence

`RenderQualitySettings` owns nullable overrides for `resolutionScale` (finite 0.5–1), `antialiasing` (Disabled/Low/High/Temporal), `shadows` (Disabled/Low/Medium/High/Ultra), `ambientOcclusion` (Disabled/Low/High/Ultra), `textures` (Full/Half/Quarter), `objectDetail` (Low/Medium/High/Ultra), `surfaceDetail`, `vegetationMotion`, `unitBrightening` (on in every preset), `soldierMotion` (off in Low), `glow` and `sharpness` (both 0–1, 0.5 from Medium on; in Low there is no glow), `movingClouds` (off in Low), `airLight` (Off/Normal/High: Off in Low, Normal in Medium, High above), `groundCover` (Off/Low/Medium/High/Ultra), `overloadRelief` (on in every preset), `atmosphere` (Disabled/Distance/Height) and `particles` (Disabled/Low/Medium/High/Ultra). The frontend offers resolution steps 50/60/67/75/100%; fixture requests can use the full validated range. Low and High are the bounded spatial filter. Temporal blends several pictures, see [Temporal antialiasing](adr/TemporalAntialiasing.md). Low and Ultra select it, and a world resolution below 100% uses it unless another mode is chosen. `heldFrameRate` (0 or 24–500, off by default) and `smallestResolutionScale` (0.5–1) are described under [Hold a frame rate](#hold-a-frame-rate). Cosmetic decals are implemented through the instance path and have no independent settings row. Deferred rendering techniques likewise have no settings row. The [renderer feature inventory](RendererFeatureInventory.md) maps production consumers, optional paths, tests and native qualification limits.

Texture detail sets the maximum supplied mip detail, dropping at most one or two top levels. Small textures retain a usable mip; compressed top levels must preserve legal BC7 block dimensions. During a match, [asset streaming](adr/DetailAsNeeded.md) selects resident texture and mesh detail within its quality-dependent budget. The texture setting and streaming budget are separate controls. Captures load full detail subject to the selected texture setting.

Schema 5 stores preferences in `%LOCALAPPDATA%\FORGELINE\settings.json`, outside the installation. `--settings-root` supplies an isolated qualification directory. Schema 1/2 migrations preserve display, camera, bindings, grading and non-default effect choices. Legacy Low retains its previous full textures and vegetation motion through explicit overrides until the preset is selected again. Files up to schema 4 are converted once: Low keeps its full resolution without antialiasing, and Ultra keeps the shadows, occlusion, ground cover and antialiasing of High, until a preset is selected again. A malformed graphics group is quarantined and reset independently of valid display/input preferences. Other recovery follows the existing settings store contract.

Labels and descriptions live in `ForgeLine.UI/GraphicsSettingsText.resx`; the neutral resource is English and can be localized without changing the input model. The details view scrolls its supported rows, reuses bounded vertex buffers and shows below the list what the selected setting does to the speed and how much graphics memory its choice takes, see [an example](evidence/quality-levels/settings.png). [Native settings capture](qualification/graphics-settings.png) records the 1280×720 software-rendered UI, not an accepted art golden.

### Vertical sync, frame limit and low delay

These settings are stored under `framePresentation` in the settings file and apply at once, also during a match.

| Setting | Values | Default |
| --- | --- | --- |
| Vertical sync | on, off | on |
| Frame limit | off, 30, 60, 75, 90, 120, 141, 162, 237 | off |
| Low delay | on, off | off |

For a display with a variable refresh rate, switch vertical sync off and choose a limit just below its refresh rate: 141 for 144 Hz, 162 for 165 Hz, 237 for 240 Hz. Menus never use more than 60 frames per second and an inactive window never more than 30.

### HDR output

These settings are stored under `framePresentation` as `hdrOutput`, `hdrPeak` and `hdrInterface`, and apply at once.

| Setting | Values | Default |
| --- | --- | --- |
| HDR output | on, off | off |
| HDR peak brightness | from the display, 300 to 4,000 nits | from the display |
| HDR white level | 80 to 400 nits | 203 nits |

Fire, sun and tracers become brighter than white. HDR has to be on in the Windows display settings for the monitor with the game; otherwise the setting shows **Not available** and the reason. While the peak brightness is selected, a picture appears at the top of the settings. Raise the value until the inner square just disappears in the bright one. The white level only changes the interface. The reasons are in [the decision record](adr/WideBrightnessOutput.md).

### Hold a frame rate

| Setting | Values | Default |
| --- | --- | --- |
| Hold frame rate | off, 30, 60, 90, 120, 144 | off |
| Smallest world resolution | 50, 60, 67, 75, 85% | 50% |

When the graphics card needs too long for a picture, the world gets smaller and several pictures together still make one of full size. It grows again when there is time left. **World resolution** is the upper limit. The interface, markers and particles always have full size. The setting turns on temporal antialiasing. It does not help when the processor is the limit. The reasons are in [the decision record](adr/SharpPictureFromSmallerFrames.md).

### Relief in long overload

When the graphics card stays too slow for four seconds, the picture loses one part after the other, always in this order:

1. light beams and fog in valleys
2. mirror images in water and puddles
3. ambient occlusion and contact shadows
4. grass and crops beyond half their distance
5. shadows of plants away from the camera

Too slow means fewer than 30 pictures per second, or fewer than the held frame rate after the world has reached its smallest resolution. A part comes back after 20 calm seconds, and later if it was too much before. Units, markers, smoke and warnings are never reduced. The setting for overload relief switches this off.

### Recommended settings

In the first start the menu measures in its first pictures how fast the graphics card calculates. Together with its memory, the size of the window and the refresh rate of the display this gives a preset, a world resolution and a frame limit. They become the settings as long as the player has not saved any. Later starts keep the measurement and measure again only for another graphics card. The row with the recommendation shows the result and takes it over at any time. Without a measurement, for example in software, the defaults stay.

## Applying and reverting

| Change | Application |
| --- | --- |
| UI scale | Frontend preview; Pause Settings applies to the current match on Apply |
| Window size / windowed or borderless | Immediate unsaved trial, then explicit Keep |
| Vertical sync, frame limit, low delay, HDR output | Immediate on Apply, including during a paused match; HDR brightness is already visible while it is chosen |
| Graphics features / preset | Immediate on Apply, including during a paused match. The picture stands still for a moment while the renderer is built again |
| Camera pan speed / edge scroll / zoom to cursor / smooth camera, guide, UI feedback | Immediate on Apply, including during a paused match |
| Key bindings | Saved for the next match |

Pause → Settings keeps the current match paused while editing. Back returns to Pause; Resume continues the same match. Only key bindings wait for the next match.

No exposed graphics option requires an executable restart. If the new graphics settings cannot be built during a match, it goes on with the previous ones. Apply validates a complete candidate before writing it. Display trials last 15 seconds; Keep is available only after the requested surface has successfully presented and the window is not minimized. During a trial, other settings edits are frozen. Escape, cancellation, expiry and disposal restore the previous live dimensions/mode. A failed restore attempts a safe windowed configuration. Failed trials never save the candidate. Borderless uses the current monitor; windowed choices are 1280×720, 1600×900, 1920×1080, 2560×1440 and 3840×2160.

Win32 display changes run on the window owner. The frontend render owner queues surface updates and applies the existing fence-synchronized resize. A successful Present publishes dimensions for confirmation. Low-level scene-output reconfiguration rejects changes while recording, retires outstanding work, rebuilds dependent targets and restores the previous configuration on failure. A failed restoration becomes a controlled session fault.

## Capabilities and effective policy

Gameplay and native references now share [render pass composition](RenderPassComposition.md),
including actual swapchain buffer-count admission, independent atmosphere/shadow
capability gates, sampled-depth particle support and configuration restoration.
Frontend/gameplay surface suspension shares one render-owner policy. The linked
document records the create-to-dispose trace and the native checks still OPEN.

Adapter selection requires D3D12 feature level 12_0 and resource binding tier 2, with maximum supported feature level in diagnostics. Composition additionally probes FP16 texture/render-target/blend/shader-load and R32 depth shader-load support. Software adapters cap optional features to Low, including Quarter textures, no fog/AA/wind/ambient occlusion and Low shadow/particle budgets. Ground cover is off in software unless it is requested. The requested settings remain visible in diagnostics.

Software-cap diagnostics also report the reason when Low was already requested: explicit Full/High overrides may still be capped even though the profile name does not change.

Construction checks available local budget, when available, against scaled scene/depth, optional native overlay depth, shadow textures and constants, particles and a conservative 64 MiB Full texture allowance (16 MiB Half, 4 MiB Quarter). Pressure degrades Ultra → High → Medium → Low; explicit overrides cannot bypass degraded caps. Unsupported composition or insufficient Low budget selects direct native output with neutral grading and optional AA/shadows/fog/particles disabled. The allowance is a policy estimate, not a guarantee of physical VRAM residency. Runtime allocations and device removal still use controlled fault handling. There is no continuous adaptive budget polling.

At reduced world resolution, world color and depth use ceil(output × scale), while HUD, selection and command indicators retain native output dimensions. The existing composition draw reconstructs four display-linear samples with depth-guided weights and transfers nearest world depth to a native overlay depth target. Spatial AA can require up to 20 scene loads, versus five at native resolution. Thus reduced resolution saves target memory but is not guaranteed to improve frame time. See the [decision and ownership contract](adr/ValidatedGraphicsQualityAndDisplayPreview.md).

## Reproduction and measured evidence

Build the exact clean source and qualify canonical assets before capturing. Run hardware workloads sequentially; do not overlap builds or GPU tests. Existing development environment overrides remain available, including `FORGELINE_RENDER_QUALITY`. Prefer typed fixture settings for reproducible per-feature comparisons; manifests record requested settings, effective profile, fallback and actual resource dimensions.

Development overrides use `FORGELINE_RENDER_SCALE` (invariant decimal 0.5–1), `FORGELINE_ANTIALIASING`, `FORGELINE_SHADOW_QUALITY`, `FORGELINE_AMBIENT_OCCLUSION`, `FORGELINE_TEXTURE_QUALITY`, `FORGELINE_OBJECT_DETAIL`, `FORGELINE_ATMOSPHERE_QUALITY`, `FORGELINE_PARTICLE_QUALITY`, `FORGELINE_LOCAL_LIGHTS`, `FORGELINE_SURFACE_DETAIL`, `FORGELINE_VEGETATION_MOTION`, `FORGELINE_GROUND_COVER`, `FORGELINE_SOLDIER_MOTION`, `FORGELINE_FALLEN_SOLDIERS`, `FORGELINE_MOVING_CLOUDS`, `FORGELINE_OVERLOAD_RELIEF`, `FORGELINE_HELD_FRAME_RATE` (whole number), `FORGELINE_SMALLEST_RENDER_SCALE` (decimal 0.5–1), `FORGELINE_GLOW`, `FORGELINE_SHARPNESS` (both decimal 0–1) and `FORGELINE_UNIT_BRIGHTENING`. Enum values match the typed controls above; boolean values are `true`/`false`. Invalid values fail validation before renderer construction, and environment choices do not overwrite saved preferences.

```powershell
dotnet build ForgeLine.sln --configuration Release
& ./build/Invoke-RtsReferenceQualification.ps1 -Capture -Scenes @('IndustrialBase','BattlefieldCombat') -Profiles @('Low','Medium','High','Ultra') -Zooms @('CloseTactical','NormalGameplay','Strategic') -Displays 1920x1080 -Warmups 32 -Samples 128 -RepeatCaptures 8 -OutputRoot artifacts/quality-profiles
& ./build/Invoke-RtsReferenceQualification.ps1 -Capture -Scenes @('IndustrialBase','BattlefieldCombat') -Profiles Medium -Displays 1920x1080 -ResolutionScale .75 -TextureQuality Half -Antialiasing High -Warmups 32 -Samples 128 -RepeatCaptures 8 -OutputRoot artifacts/quality-overrides
& ./build/Invoke-ReferencePerformance.ps1 -Profiles Medium -ResolutionScale 1 -OutputRoot artifacts/quality-performance
```

The capture runner also accepts `-ShadowQuality`, `-AmbientOcclusion`, `-AtmosphereQuality` and `-ParticleQuality`; use its validated parameter names for enum values. Pass PowerShell arrays directly when selecting multiple profiles/scenes. The performance comparer ignores informational requested-settings metadata but rejects changed effective features, scales, assets or fixture workloads. Full raw manifests retain sampled frames; the [portable qualification summary](qualification/graphics-quality-settings.json) retains distributions, pass means, allocations, draws, LODs, logical resources, DXGI budget observations and native image hashes.

Measured rendering source is `be90ae0939255ac48c0e2fda107d0b0540fb1b29`, version 0.1.357; baseline is exact master `e12e913be4bfd61873545c5a19f195511e331e01`. Hardware is NVIDIA RTX PRO 5000 Blackwell Generation Laptop GPU, driver 32.0.15.9653, Windows 10.0.26300, .NET 10.0.12, Release, VSync off. Paired Medium camera runs use 32 warmups/128 CPU samples and 126 distinct completed GPU fences. The matched 15% gate passes mean/p50/p95/p99 in all four cases. CPU mean deltas range −1.18% to +0.59%; GPU −2.92% to +0.60%. These are bounded observations, not evidence of a speedup.

| Native 1920×1080 NormalGameplay | CPU mean ms | GPU mean ms | Instance draws | Logical textures bytes | DXGI local usage bytes |
| --- | --- | --- | --- | --- | --- |
| Industrial Low | 20.229 | 17.051 | 37 | 4,049,384 | 162,308,096 |
| Industrial Medium | 25.855 | 24.697 | 37 | 52,707,564 | 250,912,768 |
| Industrial High | 29.401 | 27.209 | 37 | 52,707,564 | 402,780,160 |
| Industrial Ultra | 31.464 | 29.591 | 39 | 52,707,564 | 402,796,544 |
| Combat Low | 22.293 | 21.071 | 30 | 4,049,496 | 162,373,632 |
| Combat Medium | 26.854 | 26.535 | 30 | 52,708,956 | 251,043,840 |
| Combat High | 27.993 | 27.489 | 30 | 52,708,956 | 402,845,696 |
| Combat Ultra | 28.950 | 28.609 | 32 | 52,708,956 | 402,862,080 |

The 24 profile cases and six 75%/Half/High-AA cases pass eight exact readbacks each, with zero binding/submission faults or fallback meshes. Eight additional CombatSupportRepeated cases exercise four profiles at tactical/strategic zoom with the production 1,000-object fixture (short 8-warmup/32-sample functional runs). The WARP request Ultra/50%/Full/High shadows/particles resolves to Low/Quarter/Low shadows/particles, with the reason and original overrides retained; two repeat readbacks agree.

The Windows x64 development package from the same clean rendering source passes two-publish manifest reproducibility and an extracted-install smoke run. All 492 canonical asset payload hashes agree; the runtime root also contains its manifest and the two established startup media files, with no authoring or temporary files. An extracted-package 75%/Half/High-AA combat reference passes eight exact readbacks and matches the source PNG SHA256 `6C782216DAFBE17E5383EED4A7A5742BD980AD78803747DAD9AF880A337096E2`. Normal windowed and borderless smoke runs present 48/36 frames at 1600×900/5120×2160 with zero texture/material binding failures. The separate extracted-package smoke presents 103 frames at 1600×900. Synthetic smoke stress uses existing development primitives; the production 1,000-object reference is the no-fallback asset test. These functional results do not qualify sustained frame rate or physical-monitor legibility.

At 75%, the 1920×1080 output has 1440×810 world targets: scene payload 27,993,600 bytes, world depth 4,665,600 and native overlay depth 8,294,400. Native scene/depth are 49,766,400/8,294,400; net target savings are 17,107,200 bytes. Half texture payload is about 13.78 MB. The scaled High-AA cohort is slower in these short runs; its composition can exceed 10 ms. Lower memory is verified, a performance improvement is not.

Release builds, architecture/version checks, policy, migration, native scaling/depth/resize, settings UI and display-trial tests pass. The broad local suite recorded 1,886 tests: 1,876 passed, nine skipped and one unchanged intermittent 1,984-byte presentation-allocation assertion failed. A subsequent complete presentation run passed 837 tests with seven skips, and the new native settings capture passes. This does not turn the original full-suite run into a clean result. CI supplies the exact final-head check. Static images are not accepted goldens: physical-monitor readability, long resize/occlusion soak, real device removal, camera-motion review and sustained 60 FPS with live simulation remain unqualified. The recorded Medium GPU times still exceed the 16.67 ms engineering target.

## World environment integration

Additive schema 3 fields environment, vegetation and terrainResidency preserve neutral defaults and survive preset changes. Invalid values use existing graphics quarantine. Weather controls are development/configuration inputs with the normal next-session lifecycle; no new UI rows are introduced. See [World environment rendering](WorldEnvironmentRendering.md) for bounds and fallback.

A smaller world is enlarged [over several pictures](adr/SharpPictureFromSmallerFrames.md). With a spatial antialiasing mode, the depth-guided reconstruction of a single picture remains; it uses existing scene/depth, retains native overlays and adds no history target. Large worlds use [indirect draws](adr/ObjectsChosenByTheGraphicsCard.md). See [scalable rendering](ScalableRendering.md) for evidence and limitations.
