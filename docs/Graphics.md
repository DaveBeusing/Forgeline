# Graphics

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

The [serial rendering integration report](rendering/performance-integration/Qualification.md) distinguishes the already merged instancing, static geometry, correspondence and native-collector baseline from the current qualification. Immutable particle quad indices now use the existing initialized static-buffer arena (six 16-bit indices, 12 bytes); frame-indexed particle instance streams remain Upload memory. The native tests cover first use, bounded residency, early disposal, initialization failure and surface suspend/restore without changing the graphics interfaces or frame phases.

The explicit [graphics reference performance lane](GraphicsReferencePerformance.md) records renderer-cold/warm camera runs, allocations, resource observations and fence-qualified pass distributions. Graphics diagnostics expose the direct-queue timestamp frequency; the client collector owns benchmark evidence without changing simulation authority or normal frame recording.

Terrain surface refinement retains the existing four-layer/thirteen-texture pipeline, thirteen-sample ceiling, 64-DWORD direct root signature and 40-DWORD buffered shadow receiver. Pixel-footprint-filtered color/normal detail and Rock-only slope-adaptive coordinates share existing textures and passes. Construction-time settings validate before native allocation; no new GPU target or descriptor class is introduced. Vegetation uses copied, viewer-authorized instance transforms with the same phase in World and SunShadowDepth. Authoring ranges, culling/LOD policy and qualified viewpoints are described in [World Asset Presentation](WorldAssetPresentation.md); the architectural choice is recorded in [Bounded Terrain Surface Refinement](adr/BoundedTerrainSurfaceRefinement.md).

The optional [render-owner telemetry](rendering/render-engine-upgrade/Telemetry.md) is an owner-thread observation interface alongside the existing graphics contract. New explicit native records retain raw begin/end ticks, queue fences and device/resource generations; default `GraphicsDiagnostics` layouts remain unchanged. Logical live/retiring bytes, staging, descriptors and pending uploads are distinct from DXGI usage and physical allocation, which remains unavailable.

<details>
<summary>On this page</summary>

- [Purpose](#purpose)
- [External Bindings](#external-bindings)
- [Ownership Boundary](#ownership-boundary)
- [Adapter Selection](#adapter-selection)
- [Debug Layer](#debug-layer)
- [Swap Chain](#swap-chain)
- [Frame Lifecycle](#frame-lifecycle)
- [Resize and Minimize](#resize-and-minimize)
- [Command Submission Boundary](#command-submission-boundary)
- [Production static-mesh material path](#production-static-mesh-material-path)
- [Production terrain material path](#production-terrain-material-path)
- [Resource Foundation](#resource-foundation)
- [Shader Compilation](#shader-compilation)
- [Scene Lighting, Exposure, and Output Transfer](#scene-lighting-exposure-and-output-transfer)
- [Diagnostics](#diagnostics)
- [Validation](#validation)
- [Deferred Rendering Work](#deferred-rendering-work)
- [Render-thread ownership](#render-thread-ownership)
- [Player interaction overlays](#player-interaction-overlays)
- [Explicit passes and optional linear scene output](#explicit-passes-and-optional-linear-scene-output)
- [Directional shadows and contact occlusion](#directional-shadows-and-contact-occlusion)
- [Ambient occlusion](#ambient-occlusion)
- [Fine surfaces](#fine-surfaces)
- [Temporal antialiasing](#temporal-antialiasing)
- [Ground cover](#ground-cover)
- [Direction of scene depth](#direction-of-scene-depth)
- [Atmospheric fog and scene depth](#atmospheric-fog-and-scene-depth)
- [Depth-aware GPU particles](#depth-aware-gpu-particles)
- [Final image and quality profiles](#final-image-and-quality-profiles)
- [Mechanical rigid parts](#mechanical-rigid-parts)
  - [Battlefield effect refinement](#battlefield-effect-refinement)
- [World environment integration](#world-environment-integration)
- [Combat and industrial effect integration](#combat-and-industrial-effect-integration)
- [Scalable object submission and reconstruction](#scalable-object-submission-and-reconstruction)

</details>

## Purpose

`ForgeLine.Graphics` owns the ForgeLine Engine graphics backend for Windows x64. The backend remains intentionally narrow and RTS-focused: it provides Direct3D 12 device, swap-chain, frame-resource, synchronization, shader, geometry-buffer, texture, descriptor, sampler, depth-buffer, indexed-submission, and diagnostics foundations while terrain/world ownership remains outside the graphics layer.

Simulation and headless execution remain independent from graphics.

## External Bindings

The backend uses the centrally pinned Vortice.Windows packages:

- `Vortice.Direct3D12` 3.8.3
- `Vortice.DXGI` 3.8.3
- `Vortice.Dxc` 3.8.3

These packages use the MIT license and provide the maintained .NET bindings for D3D12, DXGI, and DXC used by this repository.

## Ownership Boundary

`ForgeLine.Client` owns application composition.

`ForgeLine.Platform.Windows` owns the HWND lifecycle and exposes only `IWindow.NativeHandle`.

`ForgeLine.Graphics` consumes that opaque native handle and owns:

- DXGI factory
- selected adapter metadata
- D3D12 device
- direct command queue
- one command allocator per swap-chain frame
- reusable graphics command list
- flip-discard swap chain
- RTV descriptor heap
- back-buffer resources and views
- frame fence values and wait event
- graphics buffer allocations created through the device
- DXC shader compilation
- root signatures and graphics pipeline state created through the engine-facing pipeline contract
- shader-visible SRV descriptor heap and descriptor allocation/reuse
- immutable GPU-local 2D texture resources and their staged uploads
- centralized static world/clamp sampler policy

Graphics does not own or mutate simulation state.

## Adapter Selection

Adapter selection is explicit and deterministic relative to DXGI enumeration:

1. enumerate DXGI adapters in reported order;
2. reject adapters marked as software;
3. choose the first hardware adapter with feature level 12_0 and resource binding tier 2 or better;
4. record the maximum supported feature level for diagnostics;
5. if every hardware adapter is older, stop with a message in German or English that names the adapter and the requirement;
6. if there is no hardware adapter and software fallback is allowed, use the DXGI WARP adapter;
7. otherwise fail startup with an actionable platform-not-supported error.

WARP exists primarily to keep development, remote, virtualized, and CI environments able to validate the graphics lifecycle when a hardware GPU is unavailable.

## Debug Layer

Debug builds request the D3D12 debug layer before device creation. If the optional Windows Graphics Tools component is unavailable, startup continues with an explicit diagnostic message rather than silently pretending validation is active.

`GraphicsConfiguration.EnableGpuValidation` also checks what shaders read and write. It is very slow and only used by tests.

Debug shutdown requests live-device-object reporting after owned frame resources, command objects, swap-chain resources, and synchronization objects have been released.

## Swap Chain

The initial render surface uses:

- flip-discard presentation
- `R8G8B8A8_UNorm` back buffers
- three buffers by default
- one RTV per back buffer
- VSync presentation by default

The swap-chain owner is the graphics device. Higher layers do not own back buffers or DXGI interfaces.

### Even frames and input delay

The swap chain has a waitable object. The render thread calls `IGraphicsDevice.WaitForPresentation` before it takes the newest published frame, so camera and input are as recent as possible. `GraphicsPresentationSettings` holds the two choices:

- `VerticalSync`: on waits for the display. Off presents at once with tearing allowed, where DXGI supports it. This is what displays with a variable refresh rate need.
- `LowDelay`: one instead of two pictures may wait for the display. With one, processor and graphics card work less in parallel, so the frame rate can fall.

Both change without a new device. Resizing keeps the flags and the waitable object. `RenderFrame` works without the wait, for example in captures and tests. A wait ends after 250 ms at the latest, so a hidden window cannot stop the render thread.

`FrameLimiter` in the client keeps an even distance between frames. It sleeps on a high-resolution timer and waits actively for the last millisecond. A slow frame is not made up for. Menus use at most 60 frames per second and an inactive window 30.

Once per second the client writes `[render:pacing]` with the median interval, the p95 deviation from it and the p95 time from reading the input to the end of `Present`, over the last 512 frames. The time until the display shows the picture is not included.

### HDR output

`GraphicsPresentationSettings.Hdr` asks for a wide brightness range. `IGraphicsDevice.Display` tells what the monitor with the window offers, whether the range is in use, and the peak it reports.

- The frame is drawn into a window picture with 8 bits as usual. `WideOutput.hlsl` then writes PQ with BT.2020 colors into a swap chain with 10 bits. Without HDR neither exists.
- The finished scene holds in its alpha how much brighter than the ordinary picture a place is (`WideRange.hlsli`).
- `GraphicsConfiguration.KeepsInterfaceShare` lets pipelines that blend into the window add up how much of a pixel they cover. HDR needs it.
- `ShowHdrCalibration` draws the picture for choosing the peak into a part of the window.
- Captures hold the ordinary picture.

The reasons are in [the decision record](adr/WideBrightnessOutput.md).

## Frame Lifecycle

Each frame follows this lifecycle:

```text
wait for the selected frame allocator to be reusable
    ↓
reset frame command allocator
    ↓
reset reusable graphics command list
    ↓
transition back buffer Present → RenderTarget
    ↓
bind RTV
    ↓
set viewport and scissor from current client size
    ↓
clear render target
    ↓
invoke optional engine-facing frame recording callback
    ↓
transition RenderTarget → Present
    ↓
close and execute command list
    ↓
signal frame fence and stamp recorded resource uses
    ↓
present swap chain
    ↓
advance to the swap chain's current back-buffer index
```

Synchronization waits only when a frame allocator/back buffer is about to be reused before its previous submission completed. Normal rendering does not insert a full-GPU idle wait every frame.

`WaitForIdle()` is reserved for ownership transitions that require complete retirement, such as swap-chain resize and shutdown.

## Resize and Minimize

The platform-to-graphics contract separates suspension from valid client dimensions. The platform retains the last valid non-zero client size while minimized, and the client forwards an explicit suspended surface state to the render owner.

`IGraphicsDevice.Resize` records graphics-owned surface intent instead of calling DXGI immediately. Zero or negative dimensions mark the surface suspended and never call `ResizeBuffers`. Positive resize requests are collapsed to the most recent requested size and are applied by the graphics device at the beginning of `RenderFrame`, before any command allocator, back buffer, or render-target state is reused.

On restore or a completed window-mode transition, the render owner submits the final positive client dimensions. A positive resize is processed even when the dimensions match the pre-minimize size so a suspended device has an explicit path back to an active renderable surface.

When a pending positive resize is applied:

1. wait for all outstanding graphics work using the existing frame fence;
2. release the depth target and every old swap-chain back-buffer reference;
3. call `ResizeBuffers` with the final non-zero dimensions;
4. reacquire every swap-chain back buffer;
5. recreate RTVs and the resolution-dependent depth target;
6. refresh the current DXGI back-buffer index and validate it against the configured buffer count;
7. clear per-frame fence bookkeeping;
8. publish the new surface dimensions and applied resize generation;
9. resume normal rendering with viewport/scissor derived from the new dimensions.

Intermediate Win32 resize messages produced by a platform window-mode transition are not treated as independent graphics surface states; the final valid platform state drives graphics resize/recovery.

Surface diagnostics expose suspension, occlusion, pending-resize state, requested resize generation, and the last successfully applied generation. Resize requests, synchronization/application, successful recreation, Present failures, and recovery transitions emit structured console diagnostics. A resize or Present failure is escalated with the HRESULT and device-removal reason instead of leaving the client in a silent blank state.

The swap chain uses flip-discard presentation. Defensive occlusion handling still treats an occlusion status as recoverable: rendering pauses while occluded and the graphics layer probes presentation readiness before resuming, without making occlusion a sticky terminal state.

## Command Submission Boundary

`IGraphicsDevice.RenderFrame` owns frame begin/end and accepts an optional `IGraphicsCommandContext` callback.

The command context exposes frame identity, viewport/scissor control, graphics-pipeline binding, multi-slot vertex/index buffer binding, vertex root constants, pixel texture binding, and indexed, indexed-instanced, or non-indexed draw submission. Vertex declarations distinguish per-vertex and per-instance input rates while keeping the D3D12 classification inside `ForgeLine.Graphics`. Pipelines own their root signature and pipeline state and are tied to the graphics device that created them. Texture slots are declared by the pipeline contract and become SRV descriptor tables in the D3D12 root signature. The bounded engine contract permits up to sixteen pixel SRV slots; the production terrain path deliberately uses thirteen. Terrain and world presentation use this boundary without exposing D3D12 objects to world or simulation code.

## Production static-mesh material path

The production non-terrain mesh path consumes runtime mesh version 2. Static mesh vertices carry Position, Normal, UV0, and a tangent `float4` whose W component is the tangent-space handedness. Material texturing no longer depends on mesh vertex color as surface albedo; Base Color, Normal, ORM, and Emissive come from the resolved runtime material. Instance color remains an intentional per-object/team/readability multiplier.

The textured D3D12 input layout is:

```text
POSITION  float3 @  0
NORMAL    float3 @ 12
TEXCOORD0 float2 @ 24
TANGENT   float4 @ 32
```

The vertex shader transforms normals with the inverse transpose of the instance world basis and transforms tangents forward, preserving mirrored handedness. The pixel shader orthogonalizes the tangent, reconstructs the bitangent from `Tangent.w`, converts the sampled normal from [0,1] to tangent-space [-1,1], and transforms it through the TBN basis before the shared metallic-roughness GGX response. A deterministic orthogonal tangent is used only for materials that do not require a normal map and therefore receive the flat-normal fallback.

Runtime mesh material IDs come from compiler-stable asset references. A one-material mesh can therefore preserve its source material identity through compiler output, GPU buffer creation, batching, and draw submission. Meshes explicitly marked as migration fallback do not enter the textured path; they remain visible through the existing untextured development path and are diagnosed by asset compilation.

Debug line/procedural rendering remains independent and is not forced through the production 48-byte mesh vertex format.

## Production terrain material path

The ground is divided into squares in levels, from the chunks of the map up to one square for the whole map. `TerrainTiles` prepares them while a match loads: a texture with height and slope, and for the coarse levels one with color. `TerrainPatchSelector` covers the picture with patches of 16 x 16 cells, small ones near the camera and large ones far away, and one draw call shows them all. `Shaders/TerrainPatch.hlsli` reads the heights in the vertex shader and blends each level into the next one, so there is neither a gap nor a jump. The coarse levels are always loaded, so the whole map is there with the first picture. The reasons are in [the decision record](adr/CompleteTerrainAtEveryDistance.md). The slope has eight bits for each direction. Neighboring points round it up at different values (`TerrainTexels.Surface`), because equal steps would show as level stripes on a hillside.

From far away the ground must look like one landscape. Before and after the repair of straight edges, pits, patches and stripes, in all four climates: [from 900 m](evidence/complete-terrain/distant-ground-900.jpg) and [from 420 m](evidence/complete-terrain/distant-ground-420.jpg), drawn by the software adapter.

Near the camera, each chunk has one RGBA control texture and four active materials with Base Color, Normal and ORM. All of them are read by their numbers from [the material table](adr/MaterialTable.md). A material with almost no share in a pixel is skipped. Further away the ground shows the prepared color of the coarse level.

Terrain material coordinates come from world X/Z rather than chunk-local repeating coordinates, so neighboring chunks sample the same material field at their shared edge. With surface detail enabled, three steps hide the repeating texture grid without another texture sample: smooth world-space noise bends the coordinates by up to about 50 m; textures that shrink to a few dozen pixels use smoother mips; and large dry and lush areas vary the color of natural ground, less on paved ground. The same noise frays soft material transitions, so pads and roads have worn edges. The noise uses integer world cells and is identical on both sides of a chunk border. Low quality has surface detail disabled and keeps the plain grid, soft borders and even fields. Each material applies its explicit tile scale. The control map remains chunk-local and clamp-sampled.

The shared `s0` world-material sampler provides anisotropic filtering and trilinear mip transitions for tiled material textures. `s1` provides linear clamp filtering for the control map. Normal maps are decoded and renormalized after weighted blending; ORM is blended linearly. The blue ORM channel holds the height of the material; ground is never metal.

With surface detail enabled the ground also gets these, without another texture sample:

- **Borders by height:** where materials meet, the higher one wins. Stones stick out of soil and grass closes over flat ground. From about 0.12 m per pixel this fades into the plain weights.
- **Steep slopes:** every material is projected from the side, not only rock.
- **Fields:** furrows, passes and wheel tracks follow the direction of the field, and harvested fields show stubble. The outer 7 m are the headland, where machines turn, and have no rows. Narrow rows fade before they get smaller than two pixels; wider passes stay visible from high above.
- **Water:** ground that lies lower than its surroundings within 56 m is darker and smoother. Grass thins out there and puddles fill the lowest places of open soil.

Bare ground also marks starting bases and crossings on every map. [The village before and after, and a harvested field, all from 40 m](evidence/ground-materials/village-before-after-field.jpg), drawn by the software adapter.

A small texture per chunk carries what the shader needs: brightness, the direction across the rows with twice its angle, their strength, and wetness above zero or stubble below it. A chunk without fields and wet ground has none. Twice the angle makes opposite directions equal and lets the rows of two fields cancel out where they meet at a right angle. The reasons are in [the decision record](adr/GroundMaterialsWithHeight.md).

## Water

Central Divide and Split Basin have a river in the blocked divide. `AuthoredWater` describes it as a line of points with width and depth, and `MapWater` works out the rest from the ground. The river is part of the visual map profile (`TerrainPresentationProfile.Water`). The data of the maps and their gameplay identity do not know it.

- **Ground:** inside the blockers the drawn ground is cut down to a gorge. In crossings it stays as it is, and the water is a layer of up to 0.6 m that vehicles drive through. Where players can build inside a blocker, the river runs underground. There the gorge ends in a round bank, and a piece of less than 48 m between two such places stays whole. The edge at the top runs in and out by up to 14 m, because the sides of a blocker are straight. `MapWater.Ground` is the ground to draw; picking, sight and movement keep using the ground of the simulation.
- **Check:** `MapWater.Validate` rejects water outside of blockers and crossings, deep water in a crossing, and blockers without water.
- **Native checks:** water-light captures use the actual graphics surface dimensions for light projection, readback size and pixel locations. Win32 can enlarge narrow requested windows. The light-on/off check covers both GPU-built clusters and the CPU cluster path used by diagnostic captures at small and regular window sizes.
- **Drawing:** `WaterRenderer` draws one mesh after everything solid, in the same submission as the particles. It reads the scene depth: thin water is clear, deep water is dark green, and the shore is where the depth reaches zero. The waves are computed and need no texture. They follow the flow in two pictures that take turns. The time counts as terrain.
- **Reflections:** the water mirrors the sky of the time of day, and from High on also banks, bridges and vehicles that the picture shows. Closed clouds hide the disc of the sun, so the waves then mirror only its glow and no glints.
- **Sun:** the sun does not move during a match, so each point of the mesh stores how much sunlight reaches it past the walls of the gorge.
- **Foam:** in rapids, beside the deck of a bridge, where a road runs through a ford, and along the shore.
- **Traces:** vehicles leave rings behind them, and impacts throw up spray instead of soil. Craters do not stay in water.
- **Maps:** the minimap shows the visible parts of the river, also under the fog, because every player knows the terrain.
- **Bridges:** crossings are drawn even when no unit sees them, in the state in which the player saw them last.
- **Cost:** the setting **Surface detail** controls it. Low draws half of the waves and only one of the two pictures.

[Bridge and ford before and after](evidence/water/bridge-and-ford-before-after.jpg), drawn by the software adapter. A device without readable depth shows the gorge with wet ground but no water. The reasons are in [the decision record](adr/RiversInTheBlockedDivide.md).

## Landscape beyond the border

A map does not end in darkness. `LandscapeBelt` continues it by at least 1,500 m on all sides. The client creates it once while a match loads, from the drawn ground of the map, so the same map always has the same surroundings. Authored and generated maps both have it.

- **Ground:** the heights and materials of the border continue outward and turn into rolling hills. Fields and woods lie between them. A wall that hangs down at the border closes the gap to the finer ground of the map.
- **River:** it leaves the map with its width and level and flows on through a valley.
- **Woods:** `LandscapeWoods` plants trees in the two rings of chunks next to the map. The renderer keeps at most 256 chunks of plants, so a map with more than 144 chunks has one ring or none. Further out, darker ground stands for the woods.
- **Haze:** from 450 m outside the border the land fades into the haze color of the [time of day](#match-daylight), and the same color fills the sky (`SceneBackground`). A material of its own (`LANDSCAPE`) does this, so the ground of the map does not pay for it.
- **Border line:** `MapBorderLine` draws a thin line where the map ends. It appears when the camera looks at a place within 90 m of the border from less than 400 m away, and for three seconds when an order is given within 60 m of it.
- **Limits:** the surroundings are only a picture. Movement, building, picking and sight end at the border, and the camera has the same limits as before.
- **Cost:** 33 x 33 points per 512 m, without further levels of detail. **Surface detail** and **Vegetation** in the graphics settings control it, like the ground and the trees of the map.

[Border before and after](evidence/landscape/border-before-after.jpg), drawn by the software adapter. The reasons are in [the decision record](adr/LandscapeBeyondTheBorder.md).

## Terrain texture budget

A chunk near the camera has at most four materials. A pixel reads the control texture, the slope, the field texture if the chunk has one, and three textures for each material with a visible share. Far ground reads only slope and color. Material textures are shared. A chunk owns its height, control and field textures, about 23 to 27 KiB. No descriptors are allocated during ordinary frames.

## Resource Foundation

`IGraphicsDevice.CreateBuffer` establishes explicit buffer ownership for GPU-local default-heap buffers and CPU-visible upload-heap buffers. `IGraphicsBuffer.SetData` provides bounded initialization of upload buffers. The terrain renderer has one index buffer for all patches and writes the list of patches in each frame. Repeated world presentation uses one upload instance stream per swap-chain frame index so transform/tint data can be refreshed only after that frame resource has been synchronized for reuse.

The returned `IGraphicsBuffer` is caller-owned and disposable. Graphics resources must be released before the graphics device is destroyed. Debug live-object reporting helps surface lifetime violations.

`IGraphicsDevice.CreateTexture` accepts validated immutable 2D texture data containing width, height, format, color space, and a complete supplied mip set. D3D12 textures are created in the default heap, every supplied mip is copied through D3D12 copyable footprints on the copy queue, and the staging memory is reused only after the upload fence completes. Static textures are not uploaded per frame.

Every live texture owns one shader-visible SRV descriptor. Descriptor indices are allocated from the graphics-owned heap and returned for reuse only when the texture is disposed after GPU retirement. Raw D3D12 descriptor handles never cross into simulation or gameplay state.

Pipelines that declare pixel textures receive centralized static samplers: `s0` is the world-material sampler using wrap addressing, trilinear mip filtering, and anisotropic filtering; `s1` is a deliberate linear clamp sampler. Presentation code selects stable material/asset IDs and binds `IGraphicsTexture` objects; it does not create D3D12 sampler or descriptor state.

### Memory and uploads

Meshes, textures and frame data come from shared heaps of 8 MiB, one pool for each kind. Resources above 1 MiB and everything that the graphics card draws or computes into have memory of their own.

Uploads run on a copy queue next to the drawing. A mesh or texture can be used right after it was created: if its copy still runs, the graphics queue waits for it. Loading that can wait should ask `IGraphicsDevice.UploadBytesLeft` before each step and go on after the next frame when it is zero.

In a match, textures and models start coarse and [get the detail that the picture needs](adr/DetailAsNeeded.md), within a budget for each quality level. `AssetStreamingSettings.Configure` turns this on for the renderers that are created after it.

`GraphicsDiagnostics.MemoryUse` shows the memory of the device by purpose: meshes, textures, frame data, staging, targets and computed resources. `GraphicsDiagnostics.Memory` has the budget that the adapter gives the whole process.

The reasons are in [the decision record](adr/GraphicsMemoryPoolsAndBackgroundUploads.md).

## Compute work and indirect draws

The command context can run compute shaders between the draws of a frame. Everything runs on the direct queue in the order of the calls.

- **Buffers.** `GraphicsBufferDescription.Writable` creates a buffer in graphics memory that compute shaders, clears and copies can write. The same buffer can later be read by a shader, hold vertices or indices, or hold the arguments of indirect work. Shaders see it as a structured or byte-address buffer.
- **Textures.** `CreateWritableTexture` creates a texture with mips. Each mip can be read and written on its own, and pixel shaders can read the whole texture.
- **Pipelines.** `GraphicsComputePipelineDescription` states how many constants, buffers and textures a shader uses. The registers follow from these numbers.
- **Indirect work.** `DispatchIndirect`, `DrawIndirect` and `DrawIndexedIndirect` take their numbers from a buffer. The draws accept a count buffer, and `maximumDraws` limits it.
- **Counters and results.** A counter is a writable buffer that the shader changes with `InterlockedAdd`. `ClearBuffer` sets its start value. `CopyBuffer` and `CopyTexture` copy into a `Readback` buffer, and `GetData` reads it after the frame is complete.

The context changes resource states and waits for earlier writes by itself, right before each dispatch, draw or copy. A dispatch cannot read and write the same buffer or the same mip. The context rejects missing bindings and arguments beyond the end of a buffer. It cannot check what a shader does with an index, so a shader must stay inside its buffers.

Recorded frame evidence knows only direct draws. A frame that is recorded as evidence rejects compute work and indirect draws.

`DepthPyramid` fills depth mips with the farthest depth of each area, which is the smallest value in [scene depth](#direction-of-scene-depth). The GPU object-selection path uses it for [occlusion](adr/ObjectsHiddenByOthers.md). Captures and CPU-selected worlds omit that path.

The reasons are in [the decision record](adr/ComputeWorkAndMinimumGraphicsHardware.md).

## Shader Compilation

Shaders are `.hlsl` files in the `Shaders` folders of `ForgeLine.Graphics` and `ForgeLine.Presentation`. Files ending in `.hlsli` are shared parts. Both kinds are embedded in the assembly, and `GraphicsShaderText` puts an included file in the place of its `#include` line. Each file may be included once per shader.

`PipelineCatalog` lists every pipeline of the game for every combination of quality settings. Two things use it:

- **The build.** `tools/ForgeLine.ShaderCompiler` compiles all shaders of the catalog into `shaders/forgeline.shaders` next to the game. This runs in every build on Windows except debug builds. A shader that does not compile fails the build. The game finds a shader by the hash of its source text and compiler arguments, so an outdated package can never deliver a wrong one.
- **Loading.** The game creates all pipelines of the chosen quality on several threads before the match (`IGraphicsDevice.PreparePipelines`). A renderer that creates a pipeline later takes the prepared one.

Without a package, as in debug builds, the game compiles its shaders at the start. Cloud cover and wetness (`FORGELINE_CLOUD_COVER`, `FORGELINE_WORLD_WETNESS`) are free numbers written into the shader. Shaders for them are not in the package. They are compiled when the match loads, and the log names them with `[graphics:shader-compiled]`.

A new pipeline needs an entry in `PipelineCatalog`. Compute pipelines are listed in `DescribeCompute`. They are created when their renderer starts, not in advance. Tests fail when it is missing.

### Stored pipelines

The driver translates every shader again for its hardware. The game keeps the result in `%LOCALAPPDATA%\FORGELINE\Cache\Pipelines`. A file belongs to one adapter, driver version and shader package. Another driver starts a new file, a damaged file is replaced, and the four newest are kept. The folder can be deleted at any time. The log line `[graphics:pipelines-prepared]` shows how many pipelines were prepared, how many of them were stored and how long it took. Captures and measurements do not use the folder.

### Compiler

`DxcShaderCompiler` is the repository-standard HLSL compiler path.

The current foundation:

- compiles Shader Model 6.0 vertex, pixel, and compute shaders;
- uses HLSL 2021;
- enables strictness;
- treats shader warnings as errors;
- uses debug-friendly optimization settings in Debug builds and `-O3` in Release builds;
- exposes in-memory and file-based compilation;
- returns immutable engine-facing shader bytecode metadata;
- reports DXC diagnostics through `GraphicsShaderCompilationException`.

The Windows graphics smoke path now compiles the terrain vertex/pixel shaders, creates the terrain root signature and pipeline state, creates a depth target, binds indexed chunk geometry, and submits visible terrain so CI validates the native DXC and D3D12 world-rendering path.

## Scene Lighting, Exposure, and Output Transfer

World presentation uses one explicit scene-lighting configuration composed by the client render host and consumed by both terrain and repeated-instance rendering. The baseline is deliberately stable for an RTS camera rather than camera-reactive:

- one normalized directional light with an explicit color and intensity;
- light of the sky with a horizon and a glow around the sun, which materials also mirror, see [the decision](adr/LightAndReflectionsOfTheSky.md);
- ambient occlusion as a bounded local visibility modifier rather than a substitute for lighting;
- one manual exposure value;
- an ACES-fitted tone-mapping curve;
- explicit linear-to-sRGB output transfer for lit world surfaces.

Base Color textures marked as sRGB are decoded by the D3D12 SRV before material math. Normal and ORM textures remain linear data. The swap chain intentionally remains R8G8B8A8_UNorm. Linear quality profiles encode final world color to sRGB once in the shared composite; terrain/object shaders retain equivalent direct output for fallback. This avoids the previous path where linear material values were written directly to the UNorm surface and appeared substantially darker than intended.

The client quality profile defaults to Medium with linear scene composition. World lighting and particles enter frame-indexed FP16 targets; one shared fullscreen triangle applies fog, manual exposure, bounded grading, ACES, spatial AA and output transfer. Overlay UI/selection/command colors retain full-resolution output-space rendering. Direct output remains the capability/pressure fallback with neutral grading and no AA. General post chains and HDR monitor output remain deferred.

SceneLightingSettings is presentation-owned and contains the canonical defaults. Clear day is a warm sun about 38 degrees above the horizon with a weaker, cooler ambient light: sun intensity 3.0 with color 1.00/0.88/0.70, ambient intensity 0.36 with color 0.46/0.60/0.88, ground factor 0.40 and exposure 1.20. The shaders divide diffuse sunlight by pi but not ambient light, so the sun needs an intensity well above 1 for its shadows to stand out. Dawn keeps its own light in WorldEnvironmentSettings, and the menu scene has its own as well. Before and after captures: Central Divide at [120 m](evidence/clear-day/central-divide-120m.jpg), [420 m](evidence/clear-day/central-divide-420m.jpg) and [1,000 m](evidence/clear-day/central-divide-1000m.jpg), Split Basin at [120 m](evidence/clear-day/split-basin-120m.jpg). The client settings file exposes sceneExposure (validated from 0.25 through 4.0) and composes that value into the immutable scene-lighting state before the render host starts. A settings file that still holds the earlier default exposure (1.15) or haze density (0.0012) is moved to the current default when it loads; other values stay as they are. This gives development and qualification runs an explicit persisted exposure control without making exposure simulation state. Scene lighting never enters simulation state and cannot influence deterministic gameplay.

### Match daylight

A match has one of four presets: clear day, overcast, dusk or night. The player picks it in the New Game list under "Time of day"; it belongs to the match, not to the graphics settings. MatchDaylightPresets holds sun direction, sun color, ambient light, exposure, ground factor and haze of the other three presets. Clear day keeps the light above. Every preset also has a color mood and a light for units. A preset multiplies the player's exposure, and it changes only the color and density of the haze: whether haze runs at all stays with the quality profile. The HUD keeps its own brightness.

- **Color mood:** `GraphicsColorLook` changes contrast, saturation and the tint of dark and bright places after tone mapping. It is part of the composition pass, so it adds no pass, and it needs linear scene composition. Only dark places get the full contrast; pale ground would otherwise burn out. The interface, order markers and other tactical colors are drawn with their final color and do not change. The player's own color settings are applied afterwards.
- **The ground tells the time of day.** Open ground has about 60 % of its clear-day brightness at night and about 80 % under clouds. `DaylightBrightnessTests` holds the limits of 65 and 90 % for grass, dirt and concrete. Snow and sand are so pale that they would still look like day, so winter and desert lower the exposure at night (`BiomeLook.NightExposure`), and the desert gives its warm sun only to the day.
- **Units stay readable on darker ground.** They are darker than the ground, so more contrast sets them apart, not a brighter picture. That is why night is still a bright moon with a strong contrast, and why it keeps enough light from the sky in the shadows. At most 5 % of a battle may be almost black.
- **Overcast is flat.** More of its light comes from the sky and less from the sun, and there is more haze. Its contrast is raised as well, or units would sink into the ground.
- **Fires and lamps** get weaker by the same factor by which a preset raises the exposure. Otherwise the ground around a fire would burn out at night. Overcast lowers the exposure, so there they get stronger by that factor.
- **Light for units:** `UnitLight` adds a little warm light to units, most of it as a rim along their upper outline. Ground, buildings, scenery and wrecks do not get it. The setting **Unit brightening** or `FORGELINE_UNIT_BRIGHTENING=false` turns it off.
- **Check:** a reference capture of `UnitContrast` measures how far units stand out from grass, dirt, rock and concrete. The results are in [Visual budgets](VisualBudgets.md#unit-contrast).
- Every preset has one sun and one set of shadows, so it adds no pass and no draw call. Measured before the color mood existed, with version 0.1.579 at 1920×1080, Medium, on an NVIDIA RTX PRO 5000 Blackwell Laptop, the GPU time of all four presets lies within 0.01 ms: 0.57 ms for the battle scene and 0.55 to 0.56 ms for the convoy (median of 240 frames, two runs each). Only the lamps of buildings and vehicles come on at dusk and night, within the [local light](#local-lights) budget.
- Smoke, dust and debris have fixed colors made for clear day. They are darkened by the ratio of the current light to clear day.

[Four presets at three zoom levels](evidence/daylight/presets.jpg), rows from top: clear day, overcast, dusk, night, as they looked before the color mood. [Night and overcast before and after the ground got darker](evidence/daylight/darker-ground.jpg). A reference capture request takes the preset in its `daylight` field; the capture key then ends with its name. Clear-day keys are unchanged.

Two groups of reference scenes check light and ground. `UnitContrast` puts the same five units of both sides on grass, dirt, rock and concrete, without selection rings, and measures how far they stand out. `UnitGallery` shows [every unit with its wreck](UnitDuels.md#all-units-in-one-picture). `ReconDrone` shows a drone with its link, the seen ground and the remaining time. `MapCentralDivide`, `MapSplitBasin` and `MapGenerated` load a whole map the way a match does, with its ground detail, roads and terrain materials, and look at the first player's base. `MapForest` looks at the edge of a wood on a generated map and `MapFields` at a harvested field. `BattleVillage`, `BattleOpenField` and `BattleStress` show crowded battles; see [Visual budgets and reference battles](VisualBudgets.md).

The terrain shader already uses thirteen SRV descriptor tables. D3D12 root signatures are limited to 64 DWORDs, so terrain per-layer Base Color factors are packed as RGB10 values and roughness/metallic factors as paired UNorm16 values before scene-lighting constants are appended. The resulting terrain root-signature cost remains within the existing hardware limit without adding descriptors or draw calls.

Terrain, textured objects and fallback objects share GGX/Smith/Schlick direct lighting with a camera-relative view vector and the same light of the sky, see [Light and reflections of the sky](adr/LightAndReflectionsOfTheSky.md). AO affects ambient only; emissive remains linear. Screen-space normal variance broadens small specular lobes, with a 0.045 perceptual roughness floor. Terrain uses 51 direct constants plus thirteen texture tables (64 DWORDs); instances use 35 constants. No production texture allocation or asset format changes are introduced. See [material lighting qualification](PbrFoundationQualification.md) and its ADR for model limits and evidence.

The optional directional depth pass adds cast shadows and bounded local contact occlusion to this lighting path. Its coverage, quality budgets and qualification are described below.

## Diagnostics

Startup diagnostics include:

- adapter name
- hardware/software adapter state
- maximum reported feature level
- dedicated video memory
- debug-layer state
- back-buffer dimensions
- swap-chain buffer count
- present mode

Runtime surface diagnostics expose current dimensions, frame index, suspended/occluded state, pending-resize state, resize generations, submitted-frame count, and successful-Present count. The frame counters form a low-overhead qualification heartbeat: submitted frames show that command submission continues, while successful Presents distinguish an active presentation path from a renderer that is only producing GPU work.

Resource diagnostics expose current and peak loaded GPU texture count, current and peak resident texture bytes represented by supplied mip payloads, current and peak SRV descriptor usage/capacity, cumulative successful texture uploads/releases, and invalid texture-binding attempts. D3D12 frame GPU time is measured with timestamp queries resolved into a readback buffer only after the corresponding frame fence completes. When the debug layer is enabled, warning/error counts are collected through the D3D12 info queue. Presentation additionally reports resolved material count, loaded asset texture count, material/texture fallback failures, terrain control-texture count, fixed terrain texture bindings/samples per draw, CPU terrain submission time, the active scene-light direction, directional/ambient intensity, manual exposure, and tone-mapping mode.

Present and resize failures include the HRESULT, D3D12 device-removed reason, and selected adapter name.

## Validation

The repository validates the foundation through:

- full solution restore/build
- project-reference architecture validation
- focused DXC success/failure tests
- Windows graphics client smoke execution with terrain shader/PSO creation, depth buffering, persistent chunk geometry, frustum culling, and indexed draws
- the existing headless smoke and 10,000-entity stress validation
- complete solution tests

The Windows client smoke is a bounded terrain-rendering validation. CI records CPU frame timing, D3D12 timestamp GPU timing when supported, terrain draw/texture/descriptor pressure, residency peaks, texture lifetime counters, and debug-layer cleanliness. Hardware-specific GPU timing is not a pass/fail threshold on the Microsoft Basic Render Driver. Structural budgets remain gated. The terrain shader budget stays fixed at one control sample and four samples each for Base Color, Normal, and ORM per pixel before ordinary hardware anisotropic filtering behavior.

## Deferred Rendering Work

The interactive client implements unit/building rendering, compiled model loading, copied presentation extraction, fog of war, GPU object selection and occlusion. See the [feature inventory](RendererFeatureInventory.md) for consumers and fallback paths.

General-purpose post-processing chains, HDR display output, editor rendering and Vulkan remain outside the implemented scope. Existing scene composition, ambient occlusion and antialiasing are described below.

## Render-thread ownership

See [GPU Resource Retirement and Fault Shutdown](adr/GpuResourceRetirementAndFaultShutdown.md) for resource retirement, upload-write safety, bounded health counters and fatal device-loss policy.

The interactive client gives all D3D12 lifetime and submission to one dedicated render owner. Device creation, swap-chain creation, pipelines, buffers, renderer objects, `RenderFrame`, resize, `WaitForIdle`, and disposal all execute on that owner.

`GraphicsDeviceFactory.CreateForWindowTarget` accepts a copied `GraphicsWindowTarget` containing the opaque native handle, initial client dimensions, and suspended state. This lets graphics create its swap chain without reading mutable `IWindow` properties from the render thread.

Subsequent resize/minimize/restore state crosses from the platform owner as copied dimensions. A zero-sized target suspends rendering; restoration to a positive size performs the existing idle/recreate path on the render owner.

The renderer consumes immutable presentation snapshots and copied camera/debug/UI frame state. No graphics object, mutable window object, ECS registry, inventory, or simulation system crosses into the render owner.

A slow render frame can delay later GPU submissions, but it cannot execute or block authoritative simulation ticks. A slow simulation tick leaves the renderer free to reuse the newest completed snapshot.

See [Client Execution Ownership](adr/ClientExecutionOwnership.md).

## Player interaction overlays

Graphics pipelines expose opt-in non-premultiplied alpha blending; opaque rendering remains the default. The RTS information overlay opts in for marquee fill and outlines. The player world overlay reuses the bounded debug geometry source with optional screen-space line expansion, soft alpha edges and one triangle batch. The render owner applies the active DPI/UI scale. Developer line rendering retains its existing path. See [Selection and Command Interaction](SelectionAndCommandInteraction.md) for marker semantics and budgets.

## Explicit passes and optional linear scene output

The scene target accepts changing background colors and scene-light/output-space alpha tags each frame. Its fixed optimized clear still initializes the complete scene target after shared-memory activation. A differing background then fills that target with one depth-disabled fullscreen triangle before world rendering, preserving the original FP16 RGBA values. Targets are retained when the background changes. Frame diagnostics count this real draw as `BackgroundDrawCalls` (zero for the fixed clear, one otherwise); qualification includes it in the total and caps it at one, keeping other component ceilings unchanged. The extra draw's physical-GPU cost has not been measured.

`IGraphicsCommandContext.BeginPass` marks World and Overlay in their original submission order. Graphics performs optional composition at the boundary; World submission after Overlay is rejected. The render host places terrain/objects in World and all debug lines, interaction geometry, HUD, development metrics and frontend surfaces in Overlay. Loading and splash paths enter Overlay directly.

The client resolves persisted Low/Medium/High/Ultra quality and nullable feature overrides before world renderer construction. `FORGELINE_RENDER_QUALITY` overrides that profile for qualification; the legacy `FORGELINE_LINEAR_SCENE_OUTPUT=1` can still explicitly request composition, while 0 does not override the selected quality profile. Requested and actual quality plus any capability/budget fallback are published. Native allocation/removal failures retain the actionable session-fault path. See [graphics settings](GraphicsQualitySettings.md) for safe caps, display confirmation and application boundaries.

The scene target uses R16G16B16A16_FLOAT. There is one target and one SRV for all frames, because one queue runs the frames one after another. Only memory that the processor writes or reads exists once per frame. Resize recreates the target only after all frames retire. Minimize/occlusion retain the existing no-submission behavior; device loss and shutdown retain the existing ownership policy. Pipeline target formats are checked against the active pass. Only opaque world pipelines are supported in the scene target. Clear/terrain debug pixels carry an output-space alpha tag, which composition preserves. Details and future-effect constraints: [Explicit Frame Passes and Scene Composition](adr/ExplicitFramePassesAndSceneComposition.md).

`GraphicsDiagnostics.Frame` and client qualification `metrics.FramePasses` expose the target plan with size, count and memory of `Output`, `Depth`, `OverlayDepth`, `Scene` and `Shadow`, CPU submission identity, completed GPU fence, World/composition/Overlay timings and absent-feature reasons. CPU measurements cover command recording, with clear/setup included in World; they exclude allocator waits and Present. GPU measurements are delayed until fence completion and partition the measured frame. Old-size/configuration measurements are cleared. Target bytes are logical texel payload, not total driver VRAM. At three buffers, scene payload is 21.1 MiB at 1280×720, 47.5 MiB at 1920×1080 and 189.8 MiB at 3840×2160. Direct output adds zero scene bytes and zero composition draws.

Native graphics tests perform readback only on explicit qualification captures, comparing linear/sRGB material transfer, alpha, overlays, enabled/disabled composition, resize and suspension on hardware and forced WARP. Production presentation tests compare terrain, procedural objects, debug lines and terrain debug palettes at three camera distances. FP16 world precision is bounded to one 8-bit step; the tested overlay pixels are exact. New native presentation fixtures run separately from parallel CPU allocation fixtures. Existing allocation assertions remain unchanged.

The isolated hardware comparison is opt-in:

```powershell
$env:FORGELINE_PASS_BENCHMARK_OUTPUT = Join-Path (Get-Location) 'artifacts/scene-pass-performance.json'
$env:FORGELINE_BENCHMARK_DRIVER = '<installed driver version>'
dotnet test --project tests/ForgeLine.Presentation.Tests/ForgeLine.Presentation.Tests.csproj --configuration Release --no-build -- --filter-class ForgeLine.Presentation.Tests.ScenePassPerformanceQualificationTests
```

Observed on NVIDIA RTX PRO 5000 Blackwell Generation Laptop GPU, driver 32.0.15.9653, 1280×720, three buffers, VSync off, nine fixed representative terrain chunks, exposure 1.15, ACES, 64 warmups and 512 CPU samples per mode. GPU statistics sample distinct completed fences; no concurrent asset build or validation command ran during measurement.

| Camera distance | Direct GPU mean ms | Scene GPU mean ms | Composition GPU mean ms | Direct CPU mean ms | Scene CPU mean ms |
| --- | --- | --- | --- | --- | --- |
| 25 | 0.897 | 1.193 | 0.169 | 7.466 | 3.615 |
| 90 | 0.993 | 1.145 | 0.141 | 3.512 | 3.442 |
| 240 | 1.786 | 1.572 | 0.105 | 4.235 | 3.753 |

CPU figures include frame reuse/Present overhead in the benchmark's outer frame call and differ from pass-recording diagnostics. Sequential samples remain sensitive to clocks, scheduling and warmup; no CPU improvement or portable GPU threshold is claimed. This fixture excludes gameplay, objects and HUD. WARP establishes functional correctness only. Sustained full-client throughput, physical-monitor readability, extended resize/occlusion soak and real device removal remain separate acceptance work.

### How passes are ordered

`GameFrame` declares the passes of the game with the targets they read and write. `FrameGraph` checks the declaration and derives the order from it. The device builds a new graph only when settings or size change.

When a pass starts, the device changes the state of its targets, sets its timestamp and gives it a name for graphics debuggers. To add a pass:

1. Declare it in `GameFrame` with `Reads`, `Writes` (new content) or `Changes` (draws on top).
2. Call `EnterFramePass` before its first command. Do not write barriers.
3. Clear a target in the pass that writes it first. Its memory may have belonged to another target.

Wrong declarations stop with a message that names the pass and the target, for example when a pass reads a target that no pass writes. A frame may leave out passes, but it cannot go back.

The log line `[graphics:targets]` shows how much memory the targets take, how much they would take without sharing, and which kind of barriers is in use. `GraphicsConfiguration.ShareTargetMemory` and `AllowEnhancedBarriers` turn both off when you look for an error. The reasons are in [the decision record](adr/FrameGraph.md).

## Directional shadows and contact occlusion

Set `FORGELINE_SHADOW_QUALITY=Low`, `Medium` or `High` before starting the client. Omit it or use `Disabled` for the default path with no shadow allocation or extra depth draws. Unknown profiles fail explicitly. Shadows work with direct output and optional linear scene composition; UI/debug overlays remain outside lighting. Profiles are composed before renderer construction; runtime profile changes require rebuilding the renderers.

| Profile | Views | Texels per view | Largest view | Depth comparisons | Casters per view | Draws per view | Depth payload |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Disabled | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| Low | 1 | 1024² | 400 m | 4 | 1024 | 256 | 4 MiB |
| Medium | 3 | 2048² | 4,800 m | 16 | 4096 | 256 | 48 MiB |
| High | 4 | 2048² | 4,800 m | 16 | 8192 | 256 | 64 MiB |

The views follow the ground that the camera sees, from the bottom of the picture to the top. They lie side by side in one map. Each view moves in whole texels and changes its size in fixed steps, so shadow edges stand still while the camera moves. Near its border, a view blends into the next one, and the last one fades out. Low has a small largest view, so its shadows end earlier when the camera is far away.

Terrain uses at most 128 draws per view, and objects use the rest. VFX and hidden entities do not cast. Objects and terrain that an earlier view shows completely are left out of later views, and so are objects smaller than 1.5 texels. If a limit is reached, the largest objects on screen are drawn first. The reasons are in [the decision record](adr/ShadowViewsAlongTheVisibleGround.md).

In Medium and High the views behind the first [keep what does not move](adr/KeptShadows.md) in a second map of the same size. A frame copies it and only draws what moves. While shadows are kept, a view may use four times as many casters. Captures draw everything anew.

The graphics device owns one R32 typeless target with a D32 depth view, an R32 shader-resource view and one SRV. All frames share it, like the scene target. Configure/disable, suspension, resize and fatal device-loss ownership follow the established frame contract. Its resolution does not depend on the window, but it lies in the same heap as the other targets and is created again with them. Buffered per-draw constants keep terrain within the root-signature budget; the fixed arena adds 3 MiB at three buffers, independently from depth texel payload. Neither figure is total driver VRAM.

Low weights four depth comparisons bilinearly, and Medium and High weight 16 with a soft tent; receiver-plane correction and bounded bias address sloped receivers. The correction may grow with the angle between slope and sun: with one limit for all slopes, hillsides that turn away from a low sun showed level stripes. Shadows attenuate direct light only. Local contact occlusion uses actual depth-blocker separation, fades to zero within 1.5 metres and affects ambient by at most 15% (12% default). It is separate from material AO and is off while [ambient occlusion](#ambient-occlusion) is on. Hemisphere ambient, emissive, exposure and output transfer remain intact. See [Directional Shadow Depth and Contact Occlusion](adr/DirectionalShadowDepthAndContactOcclusion.md).

`GraphicsDiagnostics.DirectionalShadows` and client qualification `metrics.directionalShadows` report profile, texels per view, number of views, target bytes, descriptors, successful CPU submission identity, draw/caster counts, CPU recording cost and completed-fence GPU shadow time. `Frame.Plan.Shadow` includes the target/lifetime contract. World pass timings exclude the depth pass; total GPU frame timing includes it. Asset texture residency excludes render targets, which are reported separately. Visual qualification retains the existing terrain/material budgets and adds only the explicit shadow draw/descriptor counts.

The timings below were measured with the earlier single map. [Visual budgets](VisualBudgets.md) has the current cost in the reference battle.

Hardware qualification command:

```powershell
$env:FORGELINE_SHADOW_BENCHMARK_OUTPUT = Join-Path (Get-Location) 'artifacts/directional-shadow-performance.json'
$env:FORGELINE_BENCHMARK_DRIVER = '<installed driver version>'
dotnet test --project tests/ForgeLine.Presentation.Tests/ForgeLine.Presentation.Tests.csproj --configuration Release --no-build -- --filter-class ForgeLine.Presentation.Tests.DirectionalShadowPerformanceTests
```

Observed on NVIDIA RTX PRO 5000 Blackwell Generation Laptop GPU, driver 32.0.15.9653, 1280×720, three buffers, VSync off, nine representative chunks and 1000 opaque instances. Each sequential Disabled/Low/Medium/High pair uses 64 warmups and 256 samples. GPU statistics use distinct completed fences. No concurrent asset compilation, build or validation command ran during the measurement.

| Camera distance | Disabled total GPU ms | Low total / depth GPU ms | Medium total / depth GPU ms | High total / depth GPU ms |
| --- | --- | --- | --- | --- |
| 120 m | 1.67 | 3.76 / 0.72 | 4.19 / 1.20 | 4.17 / 1.22 |
| 420 m | 2.93 | 4.02 / 0.77 | 4.46 / 1.31 | 4.55 / 1.29 |
| 1000 m | 2.68 | 3.74 / 0.88 | 4.20 / 1.27 | 4.17 / 1.20 |

Disabled CPU means were 8.33/4.00/3.92 ms; enabled means ranged 4.48–5.31 ms and include frame reuse/Present. Sequential clocks/scheduling make the first result unsuitable for claiming CPU improvement. These are workload-specific costs, not a sustained full-client FPS guarantee. The initial pre-change terrain-only scene-pass baseline is recorded separately and is not numerically compared against this denser workload.

WARP regressions cover enabled/disabled pixels, hidden-caster invariance, identical static frames, direct/linear output, disable/re-enable, resize/suspend, descriptor reuse, invalid matrices and pass/configuration faults. Reference zooms 120/420/1000 m and raster scales 100/150/200% pass; raster scaling does not qualify physical monitor transitions. A 10000-instance test confirms the Low 1024-caster cap. Native production-client windowed/borderless qualification also exercises real Directorate assets with Medium shadows and linear output. Physical-monitor legibility, moving-unit/shimmer review under arbitrary camera motion, long occlusion/resize soak and actual device removal remain manual acceptance work.

## Local lights

Fires, shots, explosions, welding, running smelters and building lamps light the terrain, objects, plants, water and smoke around them. The design is described in [Clustered local lights](adr/ClusteredLocalLights.md).

| | Low | Medium | High | Ultra |
| --- | ---: | ---: | ---: | ---: |
| Lights at once | 0 | 1,024 | 1,024 | 1,024 |
| Of these with shadows | 0 | 4 | 8 | 8 |

- Bursts fade within 0.1 to 1.7 seconds. The fire of a wreck burns down during its last 12 seconds.
- Lamps stand before powered, finished buildings. They stay off on a clear or overcast day, are partly on at dusk and fully on at night.
- Far lights that stand together are drawn as one light with the same brightness. At most 24 lights reach one place; the least important ones fade before they go.
- Shadows of local lights appear at dusk and night. Vehicles, buildings and houses throw them, but hills, trees and infantry do not. Only lights that last at least a second get one.
- `LocalLightRenderer.Diagnostics` reports candidates, drawn lights, grouped lights and shadows.
- Fires flicker slightly. With reduced motion they burn steadily.
- Local lights need directional shadows. `FORGELINE_LOCAL_LIGHTS=false` or `localLights` in the graphics settings file turns them off; the image then matches the one without the feature.

[Comparison](evidence/local-lights/explosions.jpg): lights off, lights on, and lights on in a trial night. GPU time on the reference machine has not been measured. [Night battle](evidence/local-lights/night-shadows.jpg): the ground grid without shadows above, clusters with shadows below, rendered in software with textures at a quarter of their size.

## Ambient occlusion

Corners, trenches and the ground under vehicles get less light from the sky. `FORGELINE_AMBIENT_OCCLUSION=Disabled`, `Low` or `High` selects the quality; it needs linear scene composition. Two passes read the world depth after the last world draw: a search at half resolution and a smoothing at full world resolution. The composition then darkens only the share of sky light, which world shaders write to the alpha of the scene target. A new opaque world shader has to end with `SURFACE_ALPHA` from `PbrLighting.hlsli`.

`GraphicsDiagnostics.AmbientOcclusion` reports quality and memory, and the pass timings have an entry `AmbientOcclusion`. The reasons are in [the decision record](adr/AmbientOcclusionOfTheSkyLight.md).

With `ContactShadows` the smoothing pass also follows the sunlight back for up to 1.6 m and writes the lit share to a second channel (`SceneShade.hlsli` applies both). It is on in High and Ultra.

## Fine surfaces

Materials name what each cell of their texture is made of with `fineSurfaces` (see [the asset pipeline](AssetPipeline.md)). Up to 130 m from the camera `FineSurface.hlsli` adds relief, tone and roughness of paint, metal, concrete, brick, wood, cloth and rubber, the dust of the climate and bare spots on damaged objects. `build/Author-Surfaces.py` draws the textures. The reasons are in [the decision record](adr/FineSurfaces.md).

## Temporal antialiasing

`FORGELINE_ANTIALIASING=Temporal` or the setting **Anti-aliasing** blends several pictures, which calms fences, grass and other thin objects. It needs linear scene composition.

- The client calls `SetTemporalView` before the world is drawn. It draws moving instances between `BeginMotionPass` and `EndMotionPass`, after the opaque world and before particles.
- `BeginMotionPass` returns the cameras of this picture and of the one before, or nothing when there is no earlier picture.
- A renderer writes the way back to the earlier position in shares of the picture. Everything it leaves out only moves with the camera.
- `GraphicsDiagnostics.Temporal` reports the number of blended pictures, resets and memory, and the pass timings have an entry `TemporalAntialiasing`.

- The composition sharpens the calm picture a little, because averaging makes it softer. The strength follows the setting **Sharpness**.
- Some graphics cards leave the outermost pixels empty while the picture is shifted. These pixels keep their earlier color, and haze and particles use the depth of the neighbor inside (`DepthInside` in `Depth.hlsli`).

The reasons are in [the decision record](adr/TemporalAntialiasing.md).

### Smaller world, full-size picture

- With a resolution scale below one, or with `VariableScale` in `GraphicsSceneOutputSettings`, the blend also enlarges. `EnlargesOverTime` tells whether it does.
- Everything after the blend, from water to the composition, works in the size of the window. `WorldScale` is the size of the world in this picture.
- `SetWorldScale` changes the size between two pictures without creating anything. It needs `VariableScale`.
- `ResolutionController` chooses the size from measured times. `HeldFrameRate` in the client gives it the time of each finished picture together with the size that picture had.
- Another filter implements `ITemporalFilter`.

The reasons are in [the decision record](adr/SharpPictureFromSmallerFrames.md).

## Ground cover

Dense grass and crops stand around the camera. The setting **Grass and crops** or `FORGELINE_GROUND_COVER` chooses `Off`, `Low`, `Medium` or `High`. The cover is only a picture: it has no entities and no effect on sight, cover, movement or construction.

- **What grows:** meadow grass and dry grass follow the drawn ground materials, and reeds grow on mud. Fields get wheat, a low crop or, after the harvest, stubble. Paved ground, rock, streets, yards with gravel and houses stay free. `GroundCoverField` decides it from the map alone, so a map always shows the same cover.
- **How it is drawn:** a shared mesh holds the blades of 4 x 4 m. `GroundCoverRenderer` draws it once per visible patch. 64 bytes per patch hold the height of the ground, its color, and two bits for each square of half a meter: does something stand there, and does it lie flat. A background task builds the patches in cells of 32 m.
- **Distance:** up to 45 m every blade is drawn. Further away there are fewer and wider ones. Each blade shrinks before it goes, so nothing pops up while the camera moves. At the end of the range the cover sinks into the ground and takes its color.
- **Traces of a match:** vehicles press the cover down. Craters, buildings and roads remove it. `GroundCoverTraces` remembers this for the whole match and only knows what the player has been shown.
- **Wind and light:** the cover moves in the wave of the trees and with short gusts. It receives shadows and the light of fires and lamps, but casts no shadows. The lower part of the blades is darker instead.
- **Height:** no plant is higher than 0.9 m, so the upper half of a standing soldier stays visible.
- The block models of wheat and crops become the low ground of the field where the cover grows. They rise to their full height where it ends, so distant fields keep their color.
- The cover is timed as the pass `Vegetation`, together with trees and bushes. A capture manifest lists cells, patches and triangles in `groundCover`.

The reasons are in [the decision record](adr/GroundCoverAroundTheCamera.md).

## Forests

Trees, bushes, dead trunks and stumps come from one kit of 26 models with leaves cut out of a shared picture.

- **Plants:** oak, beech, birch, poplar, spruce and pine in three shapes each, hazel, hawthorn, elder and juniper, two dead trunks and two stumps. `ForestCatalog` holds their names and sizes. `build/Author-Forest.py` creates them, see [Asset pipeline](AssetPipeline.md#forest-kit).
- **Leaves:** crowns are clusters of small planes with leaves. The pixel shader cuts them out and smooths the edge with the samples of multisampling. The normals follow the crown and not the single plane, so a crown is shaded as one round shape. Light from behind shines through the leaves (`LeafLight` in `PbrLighting.hlsli`).
- **Distance:** a tree has four levels, from 1,500 to 4,000 triangles nearby down to a [view card](#view-cards) of two triangles far away. The size on the screen chooses the level (`SelectForestLevel`). Every tree has limits of its own, so a wood changes tree by tree. Right at its limit a tree shows both levels, each with its share of the pixels, so nothing jumps.
- **Shadows:** shadows are cut out like the leaves and use the third level or a coarser one. The card turns to the light and shows what the light sees.
- **Wind:** the whole plant bends in the wave of the wind, as before. View cards stand still, because at their size a crown would move by less than a pixel.
- **Places:** new skirmish maps use the profile `scatter.temperate.v2` with woods, clearings and rows of trees, see [Deterministic environment scatter](EnvironmentScatter.md#version-2-woods). Older maps and saves keep every place. `ForestPalette` only shows a new plant of the same height there.
- Plants do not block movement or sight, as before.
- **Far away:** the graphics card chooses the visible plants from the whole map. Where trees become tiny, some leave one after another and the others grow a little, so a wood looks equally dense. Forests stay visible in the whole-map overview.
- **Buildings and craters:** plants under buildings, roads and conveyors go away and do not come back during the match. Craters take grass, bushes and crops. Vehicles and shells [knock over and burn](BreakableScenery.md) what stands in their way.
- **Less work for the graphics card:** the setting **Object detail** chooses how early a tree changes to a coarser level. The preset `Low` changes earliest.

The reasons are in the decision records about [the forest kit](adr/ForestKitAndWoods.md) and [plants placed by the graphics card](adr/PlantsPlacedByTheGraphicsCard.md).

### View cards

Trees, bushes and large houses that are far away are drawn as one square with a picture of the object, `ViewCard` in the asset library and `ViewCard.hlsli` in the shaders.

- **Pictures:** eight directions around the object and four heights from 10 to 85 degrees. The asset compiler takes them, see [view sheets](AssetPipeline.md#view-sheets). The square always faces the camera.
- **Between two pictures:** the pixel follows its line of sight through the depth of the picture, so the outline is right although the picture was taken from a slightly different direction. Near the middle between two directions, a fixed pattern mixes both pictures.
- **Light and depth:** the pictures hold colors, normals, the surface and the depth. Cards are lit like meshes, receive shadows and meet the ground and their neighbors at the right place.
- **Levels:** a tree changes to its card at a size of 58 pixels, a house where a meter covers 0.9 pixels. Buildings of the players keep their meshes.

![Meshes and their cards from six directions](evidence/smooth-detail/cards.png)

The same fields before and after the change, seen from 1,000 m:

![Fields and woods from above with meshes and with cards](evidence/smooth-detail/fields-before-after.jpg)

The reasons are in the decision record about [smooth detail changes](adr/SmoothDetailChanges.md).

## Direction of scene depth

Scene depth is one at the near plane and zero far away. This keeps surfaces that are centimeters apart separate at every camera distance. `GraphicsDepth.CreatePerspectiveFieldOfView` makes the projection, `GraphicsDepth.Background` is the value of an empty pixel, and shaders include `Depth.hlsli` for `ViewDistance` and `ShowsNothing`. A pipeline with `DepthEnabled` shows the nearest surface without naming a comparison. Shadow maps use the usual direction, from zero to one.

The reasons are in [the decision record](adr/ReversedDepth.md).

## Atmospheric fog and scene depth

Atmospheric fog is optional visual state, separate from tactical fog of war. Set `FORGELINE_ATMOSPHERE_QUALITY=Distance` or `Height`, or persist `sceneAtmosphere` in the client settings file. `Disabled` is the default. Invalid profiles/ranges fail explicitly; older files retain disabled defaults. An enabled profile selects the existing linear scene output automatically. Disable atmosphere before disabling that output through the graphics API.

The persisted controls are `quality`, `colorRed/Green/Blue` (linear RGB, 0–4), `density` (0–0.01 per metre), `startDistance` (0–2000 m), `baseHeight` (-1000–10000 m), `heightFalloff` (0–0.1 per metre), `maximumOpacity` (0–0.65) and `zoomCompensation` (0–1). Defaults are RGB 0.58/0.66/0.76, density 0.0005, start 100 m, base 0 m, falloff 0.02, opacity 0.5 and compensation 0.75. Density zero preserves the original scene output.

| Profile | Extinction | Additional depth targets | Depth SRVs | Additional composition draws over linear output |
| --- | --- | --- | --- | --- |
| Disabled | None | 0 | 0 | 0 |
| Distance | Exponential distance after the start threshold | 0 | 1 | 0 |
| Height | Distance weighted by exponential height density | 0 | 1 | 0 |

A pixel-center depth read reconstructs world position using the copied inverse view-projection. Height fog uses a bounded analytic segment average with a stable near-horizontal limit; deduction of start distance uses that mean density. Density is compensated toward a 420 m RTS reference using a clamped 0.35–2 multiplier. The opacity ceiling retains at least 35% of surface contribution. Fog color is mixed into linear lighting before the one existing exposure/ACES/sRGB transform. The plain fog has no temporal history, blur, neighborhood sampling or volumetric lighting; those belong to [light in the air](#light-in-the-air).

The graphics-owned depth buffer uses typeless R32 storage with D32 write and R32 sample views when enabled. The surface-owned depth payload is reused; the composition only reads it, and the overlay gets it back for writing. Resolution changes retire/recreate the descriptor with the existing idle/fault policy. Clear-depth pixels, output-space clear/debug colors and a missing camera bypass fog. Missing camera data produces an explicit diagnostic reason; incomplete frame recording never publishes an applied submission.

Enabling fog from direct output still requires the FP16 scene target: 7.0 MiB at 1280×720, 11.0 MiB at 1600×900 or 84.4 MiB at 5120×2160. There is no additional fog target beyond it. `GraphicsDiagnostics.Atmosphere` and client `metrics.atmosphere` distinguish zero additional depth-target bytes, required scene payload, one depth descriptor, effective density, successful CPU submission identity and completed-fence composition GPU time. The latter includes output transfer and fog; it is not a separate arithmetic-only fog timer. `Frame.Plan.DepthShaderReadable` declares the scene-depth contract.

HUD, minimap, tactical icons, warnings, debug lines and intelligence markers stay in the later output-space Overlay pass. Fog consumes only depth/color already rendered from authorized immutable visuals; it does not read faction data, expose hidden entities or change targetability. Existing opaque VFX keep their normal world-depth ordering. General transparent volumetric smoke/soft particles remain outside the opaque scene-composition contract. See [Atmospheric Scene Depth Composition](adr/AtmosphericSceneDepthComposition.md) and [Battlefield Intelligence](BattlefieldIntelligence.md).

### Light in the air

From Medium on, a coarse volume in front of the camera holds the light of the air: shadows of houses and hills, fog on low ground, and dust and smoke that glow next to fires. The plain fog stays below it. The reasons are in [Light in the air](adr/LightInTheAir.md).

- The setting **Light in the air**, or `FORGELINE_AIR_LIGHT`, is `Off`, `Normal` or `High`. It needs atmosphere, shadows and the finish in steps.
- `AirLightRenderer` collects the clouds of the visible effects and hands a `GraphicsAirFrame` to `IGraphicsCommandContext.LightAir`, after the local lights and before the terrain.
- `MatchDaylightPresets` sets the fog on low ground (`SceneLightingSettings.LowFog`). Clear day has none.
- Shader files: `AirLight.cs.hlsl`, `AirSum.cs.hlsl` and `AirVolume.hlsli`. `SceneFinish.cs.hlsl` puts the result over the scene.
- The time is part of the composition, the memory part of `GraphicsDiagnostics.PostProcessing.FinishBytes`.

[A battle in a town](evidence/light-in-the-air/before-after.jpg) and [in a village](evidence/light-in-the-air/village.jpg) at dusk, above without and below with it. [Clear day, overcast and night](evidence/light-in-the-air/presets.jpg), left without and right with it.

### Clouds and wind

From Medium on, clouds move over the map. Their shadows cross the ground at every zoom, and from 1,100 m of camera distance on the clouds themselves show thinly. The reasons are in [Clouds and wind](adr/CloudsAndWind.md).

- The setting **Moving clouds**, or `FORGELINE_MOVING_CLOUDS`, switches them.
- `WindField` holds the one direction and speed of the wind. Plants, ground cover, smoke and clouds use it. A test compares its numbers with those in the shaders.
- `CloudRenderer.Prepare` hands a `GraphicsCloudFrame` to `IGraphicsCommandContext.SetClouds` after the shadow pass. `CloudRenderer.Render` draws the clouds after the water and before the particles.
- `Clouds.hlsli` holds the map. `SampleDirectionalShadow` includes the shade of the clouds, so every lit material has it.
- `SceneLightingSettings.CloudShadow` sets the strength for each time of day.

[The whole map](evidence/clouds-and-wind/overview.jpg), above without and below with clouds, and [fields from closer up](evidence/clouds-and-wind/fields.jpg).

Reproducible pixel comparisons:

```powershell
$env:FORGELINE_ATMOSPHERE_CAPTURE_DIRECTORY = Join-Path (Get-Location) 'artifacts/atmosphere-captures'
dotnet test --project tests/ForgeLine.Presentation.Tests/ForgeLine.Presentation.Tests.csproj --configuration Release --no-build -- --filter-class ForgeLine.Presentation.Tests.AtmosphereIntegrationTests
```

The paired PPM captures use the production terrain/object renderers and actual 120/420/1000 m cameras. The test matrix covers 100/150/200% raster scales, static equality, hidden-object invariance, disabling and shadow compatibility. Native hardware/WARP tests compare distance extinction to an analytic reference, height extinction to independent numerical integration, and test exposure 0.25/1.15/4, exact overlay preservation, missing camera, zero density, resize/suspend, descriptor release and recording failure. Raster scaling does not qualify physical-monitor DPI transitions. Moving-camera/bridge/unit silhouettes, smoke art-direction, long occlusion/resize soak and real device removal remain manual acceptance.

Hardware comparison:

```powershell
$env:FORGELINE_ATMOSPHERE_BENCHMARK_OUTPUT = Join-Path (Get-Location) 'artifacts/atmosphere-performance.json'
$env:FORGELINE_BENCHMARK_DRIVER = '<installed driver version>'
dotnet test --project tests/ForgeLine.Presentation.Tests/ForgeLine.Presentation.Tests.csproj --configuration Release --no-build -- --filter-class ForgeLine.Presentation.Tests.AtmospherePerformanceQualificationTests
```

Observed on NVIDIA RTX PRO 5000 Blackwell Generation Laptop GPU, driver 32.0.15.9653, 1280×720, three buffers, VSync off, nine fixed representative terrain chunks, exposure 1.15 and ACES. Every sequential Direct/Linear/Distance/Height pair uses 64 warmups and 512 CPU samples; GPU statistics sample distinct completed fences. No build, asset compilation or second native qualification overlapped the measurement.

| Camera | Direct total GPU ms | Linear total / composition ms | Distance total / composition ms | Height total / composition ms |
| --- | --- | --- | --- | --- |
| 25 m | 0.92 | 1.21 / 0.19 | 1.24 / 0.23 | 1.29 / 0.25 |
| 90 m | 1.05 | 1.22 / 0.18 | 1.33 / 0.20 | 1.34 / 0.23 |
| 120 m | 1.27 | 1.44 / 0.17 | 1.48 / 0.24 | 1.43 / 0.26 |
| 240 m | 1.75 | 1.78 / 0.11 | 1.80 / 0.16 | 1.69 / 0.17 |
| 420 m | 1.82 | 1.80 / 0.10 | 1.58 / 0.15 | 1.84 / 0.17 |
| 1000 m | 1.45 | 1.48 / 0.09 | 1.48 / 0.09 | 1.61 / 0.10 |

Before the changes, equivalent 25/90/240 m direct GPU means were 1.02/1.10/1.49 ms and linear means 1.03/1.06/1.59 ms (composition 0.17/0.14/0.10 ms). Sequential total-time variation prevents claiming a total GPU or CPU improvement. The paired output-stage increment for fog is approximately 0.00–0.09 ms in this workload. CPU includes allocator reuse/Present, not only fog recording. This fixture excludes objects, simulation and HUD; WARP timings are never hardware performance evidence.

Production-client windowed/borderless qualification passed with Height fog, Medium shadows and 1000 extra instances, zero material/texture binding failures and 186 SRVs (179 asset, three scene, three shadow, one depth). Observed completed-frame GPU total/composition timings were 14.69/0.22 ms at 1600×900 and 51.53/8.61 ms at 5120×2160. These short-run samples are functional evidence, not controlled before/after comparisons or sustained FPS guarantees. High resolution materially increases output cost; Disabled retains the direct fallback.

## Depth-aware GPU particles

Graphics exposes an explicit bounded particle submission within World, after opaque terrain/instances and before scene composition/Overlay. `GpuParticleRenderer` owns an indexed quad and upload streams for ground marks, and it draws particles that are already in a buffer. [A compute step creates them](adr/ParticlesOnTheGraphicsCard.md) right before. `ConfigureParticleDepth` recreates the existing depth surface as typeless at an idle boundary and adds/shares its SRV. Large smoke goes to a target of half the width and height, which lies in the memory of the shadow map, and is laid over the scene along the edges of its depth. [Dense smoke](adr/DenseSmoke.md) describes this pass and when it is used.

The renderer can take a sheet of 256 pictures in three textures. A particle whose kind is a `ParticlePicture` plays a range of its frames; without a sheet, such particles stay invisible. The textures and the shading are described in [Layered explosions](BattlefieldEffectCatalog.md#the-picture-sheet).

Particle pipelines require alpha blending, reserve t15 for scene depth and forbid depth writes. The procedural baseline needs 33 root DWORDs (32 vertex constants plus one depth table); the current three-texture sheet pipeline needs 36, including its three texture tables. Their submission unbinds the DSV, transitions DepthWrite→PixelShaderResource and restores the world depth state before output/overlay. Linear blending is supported only by this explicit depth-aware contract; unrelated opaque pipeline rules remain. FP16 blend alpha does not preserve the negative clear/debug sentinel.

Two particle timestamps per synchronized frame measure creating and drawing the particles together and publish only after the associated fence completes. Resize resets samples, and disposal/device-removal follows existing native lifetime rules. Presentation owns admission, visual policy and copied event identity; Graphics owns resources, barriers, recording order and retirement. See [Bounded analytic GPU particles](adr/BoundedAnalyticGpuParticles.md), [Combat and logistics VFX](CombatAndLogisticsVfx.md) and [qualification](GpuParticleQualification.md).

## Final image and quality profiles

The shared scene composite has a 40-DWORD vertex constant block, one scene texture table and an additional shared depth table for atmosphere or scaled overlay-depth transfer (41/42 root DWORDs). Color decoding/lighting precede FP16 world and transparent particle drawing. Atmospheric extinction, exposure/relative white balance, ACES, bounded contrast/saturation and spatial filtering precede a single sRGB output transfer. Clear/debug sentinel centers and the subsequent full-resolution Overlay pass bypass those transforms.

At native world resolution, spatial AA reads the center once plus four clamped neighbors, detects RGB contrast, chooses the direction with lower RGB difference and retains at least 70% of the original color. Isolated one-pixel details against similar opposite neighbors halve the blend, retaining at least 85% at High. Disabled AA reads one scene sample; enabled AA reads five, with at most five corresponding depth samples under fog. At reduced world resolution, four display-linear samples interpolate the final world image: four scene reads without AA, up to twenty with AA. World color/depth are scaled; output overlays and the additional overlay depth remain native. In the single pass of the Low preset, the spatial modes have no intermediate/history chains, temporal resources or sharpening. Existing completed-fence composite timing measures the entire final image, including fog/AA/scaling.

One presentation settings resolver owns Low/Medium/High/Ultra defaults, independent overrides and construction-time budget fallback. Software selects Low and caps optional feature overrides. Available local budget, if queryable, bounds scene/depth/overlay-depth/shadow/constant-arena/particle payload plus a conservative texture allowance. Insufficient or unsupported composition falls back to the direct image and existing mesh effects. The profile remains stable during the session; existing LOD hysteresis and zoom-dependent fog/particle behavior are retained. Graphics diagnostics report actual AA, world scale, scene payload/count, intermediate/history targets, sample ceiling and completed-fence GPU time. The client qualification snapshot reports original settings, requested/active profile, actual texture/vegetation settings and fallback reason. Full ranges, deferred application and measured costs are in [Graphics Quality Settings](GraphicsQualitySettings.md).

Profile tables, measured costs, native color/UI/resize tests and capture reproduction are in [Postprocessing Qualification](PostProcessingQualification.md). The ownership and spatial-AA tradeoffs are recorded in [Bounded Spatial Postprocessing](adr/BoundedSpatialPostprocessing.md).

Explicit `IGraphicsDevice.CaptureFrame` qualification reads the native swap-chain RGBA output before Present using the existing owner-thread readback and fence retirement. It rejects suspended, pending-resize and occluded surfaces. Ordinary frames allocate/copy no readback. The client exports unscaled PNGs and verifies actual surface size, source build identity, repeated pixels and compiled runtime hashes; see [Native visual reference evidence](VisualReferenceEvidence.md). Readback stalls are excluded from timed samples and cannot qualify sustained motion.

Capture input fingerprints cover dynamic upload bytes and vertex, shadow-frame and composite constants while explicit readback is active. They exclude GPU addresses and are diagnostic evidence rather than a complete command-stream attestation. Optional `captureShadowDepth: true` reads the native shadow depth for investigation; ordinary captures leave this memory empty. Both resources remain fence-owned, and a skipped backbuffer copy rejects capture.

Native reference investigation found a High shadow-edge variance across frame targets despite identical upload fingerprints. Diagnostic depth readback changed that observation; altered readable states, an extra receiver texture and fine derivatives did not establish repeatability under broader allocation reuse. Those speculative resource/copy changes are not part of the renderer. The cause remains unresolved and exact native frame qualification must report the failed cases. The original bounded shadow targets, payload and normal frame path remain in place; receiver derivatives are evaluated before varying coverage branches.

### Glow, exposure and fine detail

From Medium on, several steps replace the single composite: glow, a slowly adapting exposure, one color table per look, and a last pass with smooth edges, sharpening and fine noise against visible color steps. `GraphicsPostProcessingSettings.InSteps` turns them on. The reasons and limits are in [Finish of the picture](adr/FinishOfThePicture.md).

- The settings **Glow** and **Sharpness**, or `FORGELINE_GLOW` and `FORGELINE_SHARPNESS`, take values from 0 to 1. The default is 0.5.
- `GraphicsColorLook.Exposure` names the usual brightness of the scenes of a preset and how far the exposure may follow. When you change the light of a preset, measure that brightness again: `D3D12GraphicsDevice.BrightnessBuffer` holds it in its second value.
- To add an operation on color, put it into `Grade` in `SceneColor.hlsli`. The single pass and the table both use it.
- Shader files: `Glow*.cs.hlsl`, `Brightness*.cs.hlsl`, `LookTable.cs.hlsl`, `SceneFinish.cs.hlsl` and `FinishOutput.hlsl`.
- `GraphicsDiagnostics.PostProcessing.FinishBytes` shows the memory. The time is part of the composition.

[Part of a battle at night](evidence/bright-light/before-after.jpg), left with the single pass and right with the steps. [All presets](evidence/bright-light/presets.jpg): clear day, overcast, dusk and night.

## Mechanical rigid parts

Compiled mechanical triangle ranges share the existing vertex/index buffers.
The presentation renderer composes at most 32 rigid transforms into 2 KiB of
stack scratch, batches each range across entities and uses the existing indexed
instance draw with a start-index offset. GPU frame buffers, fences, retirement,
shadow submission and disposal retain existing ownership. Submission metrics
include mechanical part-instance counts and transform scratch size. Static or
missing pose data uses the original whole-mesh draw. Close-range motion fades
to neutral before the existing LOD0/LOD1 hysteresis band; reduced geometry stays
static. No new GPU resources or per-entity render controllers are allocated.

### Battlefield effect refinement

Smoke, dust, sparks, blast, fire and heavy muzzle visuals share the existing
64-byte analytic particle stream and depth-fade path. Type-specific velocity,
growth, heat decay and admission diagnostics retain the procedural baseline without
additional render targets or a scheduler. The explosion playback
path additionally owns its three compiled sheet textures. See [effect contracts and qualification](BattlefieldEffectCatalog.md).

## World environment integration

World rendering combines bounded terrain residency, vegetation admission and optional session atmosphere inputs. See [World environment rendering](WorldEnvironmentRendering.md) for preparation/upload contracts, shader bounds and diagnostic interpretation.

## Combat and industrial effect integration

Particle admission overflow is suppressed; mesh fallback has an independent tier cap. Production perspective soft depth uses -Projection.M33. Shared ground/receiver marks reuse textured instancing, blend smoothly into the ground after everything solid is drawn, and never cast shadows or receive selection identity. See [combat and industrial rendering](CombatIndustrialRendering.md) for contracts, diagnostics and qualification limits.

## Scalable object submission and reconstruction

RenderWorld prepares previous-identity indices and conservative swept groups once per copied snapshot. Group rejection preserves individual frustum tests, current visibility and native overlays. Optional mesh-shader/raytracing support is reported without enabling a path. Scaled composition uses existing depth to weight four display-linear samples; native scale is unchanged. See [scalable rendering](ScalableRendering.md) for budgets, diagnostics, decisions and retained performance limitations.
