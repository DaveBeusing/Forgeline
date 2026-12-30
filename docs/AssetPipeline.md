# Asset Pipeline

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

[Graphics asset bindings](GraphicsAssetBindings.md) describes typed runtime
dependency checks, payload material/texture validation, compiler 1.12.1 slot-order
preservation and the extended residency binding inventory.

Integrated UI source/container hashes, source-less package identity and unchanged
resource-budget failures are recorded in
[graphical interface qualification](GraphicalInterfaceQualification.md).

World vegetation source geometry can be reproduced with
`python build/Author-WorldVegetation.py`. It retains the existing source paths,
stable IDs, material atlas regions and High/Reduced chains. Compile its glTF
outputs through the normal compiler; see [environment composition](EnvironmentDressing.md).

<details>
<summary>On this page</summary>

- [Optional Blender authoring](#optional-blender-authoring)
- [Purpose](#purpose)
- [Build modes and deployment integrity](#build-modes-and-deployment-integrity)
- [Canonical Directories](#canonical-directories)
- [Stable Asset IDs](#stable-asset-ids)
- [Asset Metadata](#asset-metadata)
- [Source Scale and Coordinates](#source-scale-and-coordinates)
- [Static Mesh Import](#static-mesh-import)
  - [Production mesh vertex contract](#production-mesh-vertex-contract)
  - [Material slots and migration](#material-slots-and-migration)
- [Texture Import](#texture-import)
  - [Offline mip generation](#offline-mip-generation)
  - [Runtime format and compression](#runtime-format-and-compression)
  - [Runtime texture representation](#runtime-texture-representation)
- [Material Definitions](#material-definitions)
- [Dependency Graph](#dependency-graph)
- [Incremental Compilation](#incremental-compilation)
- [Runtime Output](#runtime-output)
- [Runtime Lookup](#runtime-lookup)
- [Directorate building and infrastructure source sets](#directorate-building-and-infrastructure-source-sets)
- [Combat, destruction, and logistics VFX source set](#combat-destruction-and-logistics-vfx-source-set)
- [RTS UI semantic asset set](#rts-ui-semantic-asset-set)
- [Compiler Usage](#compiler-usage)
- [Validation](#validation)
- [Directorate shared production material library](#directorate-shared-production-material-library)
- [Current Boundary](#current-boundary)
- [Committed Vertical Slice world assets](#committed-vertical-slice-world-assets)
- [Committed Directorate Vertical Slice unit assets](#committed-directorate-vertical-slice-unit-assets)
- [Runtime Qualification](#runtime-qualification)
- [Concept surface and effect completion](#concept-surface-and-effect-completion)
- [Rigid mechanical mesh authoring](#rigid-mechanical-mesh-authoring)
  - [Battlefield effect materials](#battlefield-effect-materials)
- [Modular environment authoring](#modular-environment-authoring)
- [Operational building authoring](#operational-building-authoring)
- [Industrial building authoring](#industrial-building-authoring)
- [Logistics building authoring](#logistics-building-authoring)
- [Infantry and battlefield source owner](#infantry-and-battlefield-source-owner)
- [Combat and support vehicle source ownership](#combat-and-support-vehicle-source-ownership)
- [UI font resources](#ui-font-resources)
- [Display-referred title images](#display-referred-title-images)
- [Blender surface and LOD preparation](#blender-surface-and-lod-preparation)
- [Blender rigid motion metadata](#blender-rigid-motion-metadata)

</details>

## Optional Blender authoring

The [pinned Blender CLI](../tools/blender/README.md) provides background Check,
Script and isolated Smoke actions using Blender 5.2.2 x64 and bundled Python/bpy.
Its smoke exports real glTF 2.0 GLB and asset definitions beneath `artifacts/`, then
qualifies them through the existing compiler and source-less integrity gate.
Repeated source and runtime outputs are compared byte-for-byte. No production
source exporter is replaced; Blender is never a player/headless dependency.
Production IDs, sockets, metre scale and LOD/material contracts remain unchanged.
The [source round-trip adapter](BlenderAssetRoundTrip.md) additionally preserves
existing unit/building geometry, rigid ranges and socket frames in editable Blender
projects, exporting verified glTF/GLB source clones for this same compiler. Source
material/texture definitions stay authoritative; outputs are isolated under artifacts.

The optional [infantry skinning path](InfantrySkinAssets.md) extends the shared animation sampler with bounded glTF skins, editable four-figure rigs and CPU skinning through existing instanced draws. Skin type 6 has payload version 2 and skeletal clips have version 2; rigid version-1 clips and static meshes remain compatible.

## Purpose

[Compiled UI atlases and skin rendering](UiAtlasRendering.md) add compiler 1.10.0
and the bounded UiSkin binary payload. Authored atlas regions reference ordinary
compiled page textures and share existing manifest/container integrity.

The text-free Directorate UI skin sources and editable vector masters use this
same compiler boundary. See [skin artwork](UiSkinArtwork.md),
[surface coverage](UiSurfaceCatalog.md) and [source qualification](UiSkinQualification.md).
Reference boards stay outside source discovery and player packaging.
The [semantic artwork and native roster portraits](UiIconArtwork.md) extend this
same source contract. Their separate authoring executable is excluded from the player.

The five Directorate industrial building kits are editable JSON component
assemblies exported by `python build/Author-IndustrialBuildings.py`. Their glTF
LOD/state/module sources pass through this same compiler and verified manifest;
no renderer-side authoring bypass is introduced. See
[Industrial building production](IndustrialBuildingProduction.md).

For live per-asset timing, memory, cache decisions and development-launch diagnostics, see [Asset Startup Diagnostics](AssetStartupDiagnostics.md).

ForgeLine uses an explicit source-to-runtime asset boundary. Editable authoring files live under `assets/source/`; the Asset Compiler validates and compiles them into runtime-only artifacts under `assets/runtime/`. Runtime code consumes the compiled manifest and `.flasset` files through `ForgeLine.Assets` and never discovers authoring files directly.

The initial production baseline covers static glTF/GLB meshes, PNG/TGA textures, PBR-oriented material definitions, stable asset IDs, dependency validation, LOD/collision/socket metadata, incremental compilation, deterministic runtime paths, actionable diagnostics, and runtime lookup/loading.

Current build/startup timings, payload parity and installed-player failure evidence are recorded in [Precompiled runtime asset qualification](PrecompiledRuntimeAssetQualification.md).

## Build modes and deployment integrity

Run from the repository root:

```powershell
# Incremental authoring: verify the cache and compile only changed/damaged outputs.
pwsh ./build/Build-RuntimeAssets.ps1 -Mode development
# Explicit rebuild; leaves no previous runtime generation.
pwsh ./build/Build-RuntimeAssets.ps1 -Mode build -ForceRebuild
# Validate deployment only; does not read sources, compile or repair output.
pwsh ./build/Build-RuntimeAssets.ps1 -Mode validate -RuntimeRoot assets/runtime
# Clean-cache publishing builds its own output before copying a player package.
pwsh ./build/Publish-PreAlpha.ps1 -Configuration Release -OutputRoot artifacts/prealpha -VerifyReproducible
# CI publishes the exact root already built, qualified and used by its test gates.
pwsh ./build/Publish-PreAlpha.ps1 -Configuration Release -OutputRoot artifacts/prealpha-ci -RuntimeAssetRoot assets/runtime -VerifyReproducible
# Separate compiler processes, terminated writer and source-less validation.
pwsh ./build/Test-RuntimeAssetPipeline.ps1
```

The build helper builds the Release compiler unless `-NoBuild` is supplied after
a successful solution build. Direct CLI equivalents use `--mode development`,
`--mode build` or `--mode validate`; `--clean` is the explicit force-rebuild switch
and is rejected in validate mode. Development/build always run full runtime
qualification before success. Publishing restores/builds required projects and
requires the pinned SDK and restored dependencies (or access to their package
sources), but does not require an existing runtime cache. Its output must stay
inside repository `artifacts`; an existing archive is never replaced.

Compiler 1.10.0 emits integrity contract 1 alongside unchanged manifest format 1,
FLAS header 1 and aggregate runtime version 4. Records contain `runtimeBytes` and
full-container `runtimeHash` (lowercase SHA-256). `contentSignature` hashes the
canonical serialized manifest with that field empty and includes all record
metadata. Old unsealed caches are rebuilt once. The player requires this contract
and never invokes the compiler, including when `FORGELINE_RUNTIME_ASSETS` points
to invalid output. Legacy catalogs are inspectable through the library API but
cannot pass player or CLI deployment validation.

The player validates manifest integrity, supported versions, stable IDs, paths
and dependency existence first. Payload size/hash is checked on the same open
file before parsing when that asset is requested. Gameplay content/GPU uploads
remain deferred; an interactive menu does not promise a ready match. Missing or
corrupt required content displays/logs a startup or session failure. Rebuild in
development, or reinstall the complete player package; do not copy a manifest
alone and do not use source compilation as release recovery.

The exclusive sibling `.compile.lock` prevents concurrent cache writers, remains
held through build qualification, and is
released by process termination. After a forced stop, retry the build; output
checks repair inconsistent generations. Temporary files are ignored by cache
lookup and excluded from distribution. Publish validates all assets and checks
its copied manifest and each copied payload against the qualified snapshot,
retaining only referenced containers and runtime notices. Asset signature/tool
version are recorded in `build-provenance.json`.

See [Precompiled runtime asset integrity](adr/PrecompiledRuntimeAssetIntegrity.md)
for the compatibility and interruption contract.

## Canonical Directories

```text
assets/
  source/   editable source assets and *.asset.json metadata
  runtime/  compiler-generated output only
```

`assets/runtime/` is generated and must not be edited or committed as authored content.

## Stable Asset IDs

Every source asset is declared by one `*.asset.json` file and must define an explicit stable ID.

Examples:

```text
unit.directorate.main_battle_tank
texture.directorate.armor_albedo
material.directorate.armor
building.directorate.command_core
```

IDs are lowercase dot-separated identifiers. Segments may contain `a-z`, `0-9`, `_`, and `-`. Runtime paths are derived from the ID rather than file-system enumeration order, so moving unrelated files cannot renumber or reorder persistent references.

Once an ID is referenced by game data, treat it as a persistent content contract.

## Asset Metadata

A source asset definition is stored next to or near its authoring file:

```json
{
  "id": "unit.directorate.main_battle_tank",
  "type": "mesh",
  "source": "directorate_main_battle_tank.glb",
  "scale": 1.0,
  "materialReferences": [
    "material.directorate.armor"
  ],
  "lods": [
    {
      "level": 1,
      "assetId": "unit.directorate.main_battle_tank_lod1",
      "maxDistance": 140.0
    }
  ],
  "collisionRequired": true,
  "collisionReference": "unit.directorate.main_battle_tank_collision",
  "sockets": [
    {
      "name": "muzzle",
      "x": 0.0,
      "y": 1.8,
      "z": 4.2
    }
  ]
}
```

Supported metadata includes:

- source path;
- stable asset ID and asset type;
- explicit generic dependencies;
- material and texture references;
- LOD references;
- collision reference and collision requirement;
- named sockets/attachment points;
- optional typed rigid animation references;
- canonical source scale.

Compiler 1.11.0 supports one optional rigid-node clip per static mechanical mesh. See [rigid clip assets](RigidClipAssets.md) for supported channels, bounds and source-less qualification. Unsupported animation features fail explicitly.

## Source Scale and Coordinates

The baseline requires authored content to use one engine unit per meter and therefore requires `scale: 1.0`. Non-unit import scaling is rejected instead of being applied implicitly. This keeps source content, collision, sockets, simulation dimensions, and renderer expectations on the same physical scale.

Coordinate-axis normalization and broader DCC conversion policy should be added deliberately when the production art toolchain requires it; the first importer does not silently rotate or rescale authored geometry.

## Static Mesh Import

Supported source extensions:

```text
.gltf
.glb
```

Current supported glTF subset:

- glTF 2.x;
- static mesh primitives;
- triangle primitive mode;
- required `POSITION` as FLOAT `VEC3`;
- optional source `NORMAL` as FLOAT `VEC3`;
- optional `TEXCOORD_0` as FLOAT `VEC2`;
- optional source `TANGENT` as FLOAT `VEC4`;
- optional indices using unsigned byte, unsigned short, or unsigned int;
- embedded data-URI buffers;
- external buffers for `.gltf`;
- the binary buffer chunk for `.glb`;
- interleaved buffer views through `byteStride`.

Sparse accessors and non-triangle primitive modes are rejected with diagnostics.

### Production mesh vertex contract

Runtime mesh version 2 uses one 48-byte static-mesh vertex:

```text
Position  float3  offset  0
Normal    float3  offset 12
UV0       float2  offset 24
Tangent   float4  offset 32
```

`Tangent.xyz` stores the tangent direction and `Tangent.w` stores handedness for bitangent reconstruction. The renderer reconstructs `B = cross(N, T) * handedness` and evaluates material normal maps in tangent space.

Normals are normalized during import. If source normals are absent or unusable, the compiler deterministically accumulates indexed triangle face normals and normalizes the result. Existing position-only production assets therefore remain compilable without changing simulation or collision data.

When a material uses a normal map and valid UV0 exists but source tangents are absent or invalid, the compiler deterministically generates tangents using triangle position/UV derivatives, Gram-Schmidt orthogonalization against the vertex normal, and a signed handedness term. Mirrored UVs preserve the opposite handedness. A normal-mapped section that cannot form a valid tangent basis is explicitly downgraded to the development fallback rather than receiving fabricated tangent-space lighting.

### Material slots and migration

The ordered `materialReferences` list in the mesh asset definition is the stable material-slot table. A glTF primitive `material` index maps to the same slot index. If the source primitive omits `material`, a mesh with exactly one stable material reference uses slot zero; multiple declared slots require an explicit primitive assignment.

Runtime mesh version 2 serializes:

- explicit vertex-attribute flags;
- the production vertex stream;
- 32-bit indices;
- stable material IDs;
- contiguous draw sections with material-slot indices.

The current presentation path is optimized for the production assets in `master`, which use one material identity per render mesh/LOD. Multiple sections that resolve to different material slots remain represented in the runtime asset but are surfaced as a development fallback until split-draw batching is required by authored content. This keeps draw-call fragmentation visible instead of silently multiplying submissions.

A textured material requires UV0. A normal-mapped material additionally requires a valid tangent basis. Existing meshes that do not yet satisfy those requirements remain visible through the controlled development fallback and emit `ASSETW002`. Every compiled mesh emits `ASSETI002` with vertex/index/section/material counts, UV/tangent availability, generated normal/tangent counts, and fallback-section count.

LOD references must preserve the same stable material-reference identity and slot order. A lower LOD may simplify geometry, but it cannot silently change the material identity used for gameplay readability.

Runtime mesh version 1 is intentionally not reinterpreted as version 2. Stale runtime mesh payloads fail with an explicit recompile diagnostic; source assets remain authoritative and the Asset Compiler regenerates the new format.

Bounds are calculated from imported positions and recorded in the runtime manifest.

## Texture Import

BC7 sources can specify `textureCompressionQuality` as `fast`, `balanced` or `best`.
`fast` is for large sheets of soft shapes, such as the explosions, where a finer
search takes minutes and shows no difference.
The default remains `best`; the native production surface masters explicitly
use `balanced` to bound offline authoring cost. Invalid values are rejected
and quality changes invalidate the source cache. Runtime format, mip semantics
and resident byte sizes are unchanged by this offline setting.

Supported editable source extensions:

```text
.png
.tga
```

PNG import supports non-interlaced 8-bit RGB/RGBA input with standard PNG filters. TGA import supports uncompressed 24-bit and 32-bit true-color input with top- or bottom-origin data. Both paths preserve alpha and reject malformed input or dimensions above 16384.

Texture semantics are declared explicitly in the source asset definition. Runtime code never infers usage from a file-name suffix.

```json
{
  "id": "texture.directorate.armor_albedo",
  "type": "texture",
  "source": "armor_albedo.png",
  "textureUsage": "baseColor",
  "textureColorSpace": "srgb",
  "textureGenerateMipmaps": true,
  "textureMaxMipLevels": 8
}
```

Supported production usages are:

- `BaseColor`: sRGB. `Color` remains a compatibility alias for the same runtime value.
- `Normal`: linear tangent-space RGB normal data.
- `Orm`: linear packed data with R = ambient occlusion, G = roughness, B = metallic.
- `Emissive`: explicit sRGB or linear color space.
- `TerrainControl`: linear RGBA terrain/splat weights.
- `GenericData`: linear arbitrary data.
- `FineSurface`: linear slope, tone and roughness of a material from near, see [fine surfaces](adr/FineSurfaces.md).

Base Color is required to use sRGB. Normal, ORM, Terrain Control, and Generic Data are required to use linear color space. Invalid combinations fail during compilation.

### Offline mip generation

Mipmaps are generated by the Asset Compiler and serialized into the runtime texture. The renderer never decodes PNG/TGA or generates static world-texture mips.

By default a full chain is generated to the valid terminal 1x1 level. `textureGenerateMipmaps: false` keeps only the source level. `textureMaxMipLevels` may deliberately cap a generated chain and must be between 1 and 32.

Filtering is usage-aware:

- sRGB Base Color and sRGB Emissive convert RGB samples to linear light, average them, then encode the result back to sRGB; alpha is averaged linearly;
- linear Emissive and Generic Data are averaged channel-by-channel;
- Normal maps decode tangent-space vectors, average them, and renormalize the result before re-encoding;
- ORM is averaged channel-by-channel without gamma conversion so the AO/Roughness/Metallic channel meanings remain intact;
- Terrain Control RGBA values are averaged as linear weights and renormalized so each generated texel totals 255. A fully zero source footprint resolves deterministically to the first layer at full weight.

Odd dimensions use deterministic area coverage when reducing to the next `max(1, floor(size / 2))` mip dimension, so edge texels are not silently discarded.

### Runtime format and compression

The compiler supports `Rgba8Unorm` (default) and explicit `textureFormat: "bc7Unorm"` payloads. The Direct3D 12 runtime applies the sRGB interpretation from texture metadata when creating the GPU resource/view, including BC7 sRGB views.

BC7 compression uses the pinned BCnEncoder.Net 2.3.0 dependency (MIT/Unlicense) in the offline compiler only. Semantic resizing/mip generation runs before compression; normal maps retain all three normalized channels, and ORM remains linear RGB. BestQuality, single-thread encoding makes clean rebuilds deterministic. BC7 stores 16 bytes per 4 x 4 block, including a complete block for small mips. Validation and D3D12 upload use block rows rather than pixel rows. Top-level dimensions must be multiples of four; control maps and generic numeric data require lossless RGBA8. Invalid combinations fail with asset/source context. Terrain's legacy CPU color sampler explicitly requires RGBA8; GPU material sampling supports BC7 through the shared resource path.

### Runtime texture representation

Runtime texture payload version 3 stores:

- width and height;
- runtime format;
- explicit color space;
- semantic usage;
- mip count;
- one subresource-table entry per mip containing width, height, row pitch, absolute payload offset, and byte count;
- the contiguous mip byte payload.

Version-1 and version-2 texture payloads remain readable for compatibility. Source hash, build hash, compiler version, and runtime version remain in the surrounding `.flasset` metadata/manifest instead of being duplicated inside the GPU-facing texture bytes.

## Material Definitions

Material source files are JSON and are referenced by an asset definition with `"type": "material"`.

Example:

```json
{
  "baseColorTexture": "texture.directorate.armor_albedo",
  "normalTexture": "texture.directorate.armor_normal",
  "ormTexture": "texture.directorate.armor_orm",
  "emissiveTexture": "texture.directorate.armor_emissive",
  "baseColorFactor": [1.0, 1.0, 1.0, 1.0],
  "metallicFactor": 1.0,
  "roughnessFactor": 0.5
}
```

Texture references are added to the material dependency graph automatically and must resolve to texture assets. The compiler also validates slot semantics: `baseColorTexture` requires Base Color usage, `normalTexture` requires Normal, `ormTexture` requires ORM, and `emissiveTexture` requires Emissive. A wrong usage fails before runtime output is published.

At runtime, material payloads are parsed into the stable material contract rather than interpreted as D3D12 state. Presentation resolves material IDs to Base Color, Normal, ORM, and optional Emissive GPU texture bindings plus base-color factor, roughness/metallic multipliers, emissive multiplier, and UV scale. `ForgeLine.Graphics` owns the resulting texture resources, SRVs, samplers, upload synchronization, and descriptor lifetime.

Missing optional maps are deterministic: white Base Color, flat tangent-space normal, neutral ORM (`R=1 AO`, `G=1 roughness`, `B=0 metallic`), and black Emissive. A referenced missing/corrupt texture or material uses a visible magenta development fallback and records diagnostics instead of producing undefined rendering.

Terrain and object presentation use these unchanged factors in the shared metallic-roughness GGX shader. Base Color is decoded to linear by its sRGB SRV; normal and ORM data remain linear. The shader correction introduces no source or compiled material schema migration; see [material lighting qualification](PbrFoundationQualification.md).

The ORM convention remains:

```text
R = ambient occlusion
G = roughness
B = metallic
```

## Dependency Graph

The compiler builds an explicit graph from:

- generic dependencies;
- material references;
- texture references;
- material-owned texture references;
- LOD references;
- collision references;
- the meshes, materials and textures that a view sheet shows.

Compilation fails before output publication when a required reference is missing or when a circular dependency exists. Typed references are also validated, for example material references must target materials and collision/LOD references must target meshes.

## Incremental Compilation

Each source asset receives:

- a source hash derived from its `*.asset.json` metadata and source content;
- external `.gltf` buffer content in the source hash where applicable;
- a build hash derived from the source hash, compiler/runtime version, and dependency build hashes.

An unchanged asset with a matching build hash, compatible record versions and verified runtime size/SHA-256 is skipped. Texture import settings are part of the source `*.asset.json` bytes and therefore participate in the source hash; changing usage, color space, mip generation, or mip limits invalidates only the affected texture and its dependency chain. When a referenced dependency changes, dependent build hashes change and those dependents are rebuilt.

The compiler/runtime version also participates in the build hash, so changes to the compilation contract invalidate stale cached output deterministically. The runtime manifest is emitted in stable ID order and runtime paths are deterministic.

## Runtime Output

Generated files use the `.flasset` container. The container records:

- runtime header version;
- runtime asset type;
- serialized asset metadata;
- compiled payload.

The manifest is written to:

```text
assets/runtime/manifest.json
```

The manifest exposes source/content hash, build hash, runtime/compiler version, full-container size/hash, manifest content signature, dependencies, material/texture references, LODs, collision, sockets, and mesh bounds. Texture payloads carry only runtime-required texture metadata/subresources; source/build provenance remains in this existing manifest/container metadata.

## Runtime Lookup

Runtime consumers load compiled content through:

```csharp
var catalog = RuntimeAssetCatalog.Load("assets/runtime");
var asset = catalog.Get(AssetId.Parse("unit.directorate.main_battle_tank"));
var content = catalog.Read(AssetId.Parse("unit.directorate.main_battle_tank"));
```

The catalog validates stable IDs, duplicate manifest entries, runtime path confinement, container headers, and expected asset types.

## Directorate building and infrastructure source sets

The first building and infrastructure production baseline uses the same compiler contract as units and world assets.

Editable building sources live under:

```text
assets/source/buildings/directorate/
```

Editable road and bridge sources live under:

```text
assets/source/infrastructure/directorate/
```

The thirteen primary building assets expose LOD1/LOD2 references and share `building.directorate.module.collision_box` as a simplified visual/tooling collision contract. Shared construction and state modules reduce duplicate geometry while preserving stable IDs. Directorate road and bridge meshes compile through the same runtime manifest and are consumed by presentation only; authoritative building footprints, logistics edges, and navigation blockers remain game/simulation data.

Road presentation keeps separate stable material contracts for the main reinforced-concrete surface, the gravel/mineral shoulder transition, and damage-ready road states. Those materials reuse existing compiled texture families and therefore introduce no parallel texture loader, custom sampler path, or runtime source-file access. Curves, junctions, shoulders, and straight segments remain ordinary compiled meshes and batch through the existing infrastructure rendering path.

## Combat, destruction, and logistics VFX source set

The first VFX baseline is authored below:

```text
assets/source/vfx/
```

It uses compiled mesh, texture and material assets. Effect lifetime, distance reduction, event mapping, pooling and socket behavior are presentation contracts rather than source-asset metadata.

Stable IDs use `vfx.combat.*`, `vfx.destruction.*`, `vfx.logistics.*`, and `material.vfx.*`. Runtime code never reads the glTF or material authoring files directly.

## RTS UI semantic asset set

The initial RTS information-layer source set lives below:

```text
assets/source/ui/
```

Semantic UI IDs use the `ui.icon.*` namespace. Compiled material records provide stable identity and tint data through `RuntimeUiIconPalette`; procedural glyphs remain available for overlay and fallback paths.

The set covers resources, unit/building roles, commands, cursors, supply states, minimap/strategic symbols, and status indicators. Runtime UI code resolves IDs through `RtsUiIconCatalog`; features do not own duplicate file-path copies. `RuntimeUiIconPalette` is the single cached material/tint resolver shared by the production HUD renderers, so each surface does not reparse the same runtime material payload independently.

Production frontend and HUD surfaces also use compiled skin/atlas data (`RuntimeUiSkinData`). `UiSkinResources` prepares shared atlas pages on the graphics owner; `UiSkinBatch` draws them. Missing required production sprites fail preparation. Runtime UI does not load authoring files. See [graphical battlefield HUD](GraphicalBattlefieldHud.md#rendering-and-asset-ownership) and [graphical frontend](GraphicalFrontend.md).

See [RTS Information Layer](RTSInformationLayer.md) for mapping and presentation ownership.

## Compiler Usage

From the repository root:

```powershell
dotnet run --project tools/ForgeLine.AssetCompiler/ForgeLine.AssetCompiler.csproj -- --source assets/source --runtime assets/runtime
```

Force a clean rebuild:

```powershell
dotnet run --project tools/ForgeLine.AssetCompiler/ForgeLine.AssetCompiler.csproj -- --source assets/source --runtime assets/runtime --clean
```

The command exits non-zero on compiler errors and prints diagnostic codes with the offending stable ID and source path where available.

## Validation

The compiler currently rejects or reports:

- malformed or duplicate stable IDs;
- missing source files;
- unsupported source extensions;
- non-unit source scales;
- missing dependencies;
- typed-reference mismatches;
- circular dependency graphs;
- malformed LOD metadata;
- missing required collision references;
- duplicate or non-finite socket metadata;
- unsupported or mismatched animation references/channels;
- invalid mesh/accessor/buffer data;
- invalid or unsupported PNG/TGA content;
- invalid texture usage/color-space combinations;
- invalid mip-generation settings;
- invalid material parameters;
- material texture slots that reference the wrong texture usage;
- malformed runtime texture subresource tables or mip payloads;
- runtime path escapes.

Every newly compiled texture emits an `ASSETI001` information diagnostic containing stable asset ID/source path plus usage, color space, dimensions, mip count, runtime format, resident mip bytes, and serialized payload size. Invalid source/import state retains the existing asset diagnostic codes and source/ID context.

Tests cover successful compilation, invalid input, duplicate IDs, missing dependencies, LOD/collision/socket validation, dependency-triggered incremental rebuilds, stable runtime paths, PNG/TGA import, deterministic mip dimensions, sRGB filtering, normal renormalization, ORM preservation, Terrain Control normalization, byte-stable clean recompilation, texture-setting cache invalidation, runtime texture round trips, malformed subresource rejection, glTF/GLB import, bounds, and runtime catalog lookup.

Production authoring suites compile the complete source root. Their shared catalog
contract independently reads each declared source ID and type and requires exact
membership in the compiled manifest, with no duplicate, missing or unexpected
IDs. Compilation accounting must agree with that manifest. The suites retain
their explicit required domain IDs and material/LOD/socket checks; a valid new
source module therefore extends catalog membership without invalidating an
unrelated suite through a historical global asset total. Historical totals below
remain evidence for their recorded revisions, not current acceptance constants.

## Directorate shared production material library

The physical Directorate/world production mesh baseline now uses a shared texture library under `assets/source/materials/directorate/`. Stable mesh and material IDs are preserved; existing unit, building, infrastructure, prop, vegetation, and resource material definitions reference shared texture assets rather than introducing per-mesh material duplication.

Shared texture families are:

- painted metal;
- structural metal;
- damaged metal;
- reinforced concrete;
- resource rock;
- vegetation;
- functional status emissive.

Physical families provide Base Color, tangent-space Normal, and packed ORM. The status map is Emissive and is used only where an existing gameplay/presentation state benefits from a functional warning treatment. Texture naming follows `texture.directorate.material.<family>_<channel>`.

The original nineteen shared sources remain deterministic repository-authored 32 x 32 tileable TGA files. Their provenance is recorded beside the sources. The compiler generates complete semantic mip chains and compresses these sources to BC7. Their resident texels now occupy 26,448 bytes, compared with 103,740 RGBA8 bytes. Tests require BC7 format and the exact resident budget while retaining the existing compiled-container ceiling. The 128 x 128 shared surface ORM atlas also uses BC7. The color atlas retains RGBA8 because its compiled odd dimension is incompatible with the portable BC top-level constraint.

Existing generated/static meshes that need texture sampling but lack authored UV0 use the compiler's deterministic box-projection remediation. Projection is performed per triangle so seams can split vertices cleanly; normal-mapped materials then use the established tangent generator. Authored UV0/tangents remain authoritative when present. Compiler diagnostics report generated UV vertex counts alongside generated normals/tangents and any fallback sections.

Production material completeness is derived dynamically from the compiled runtime manifest rather than maintained as a duplicate asset catalog. The validation covers Directorate units, buildings, infrastructure, world props, resources, and vegetation. Every included mesh must resolve a production material, Base Color/Normal/ORM dependencies, valid UV0/tangents, non-fallback material sections, and LOD-stable material identity.

Conveyor proxy roles come from the production catalog's `collisionAssetId`,
`selectionAssetId` and `destroyedSelectionAssetId` fields, including explicit
collision references of its enumerated render states. Conveyor
`assetId`/`variants.assetId` and runtime physical LOD chains establish render use,
including identities outside historical family prefixes. Render use takes
precedence when an ID is shared with a proxy role, so a visible mesh still fails
for missing materials. Selection names never grant an exception. The pre-existing
collision-ID convention is retained for other families and now additionally
requires an actual `CollisionReference`; such a reference alone does not exempt
an arbitrary render identity. Proxy targets must be meshes, and their payload
geometry and enclosing bounds remain qualified even though decorative PBR
channels are not required.

Intentional non-physical categories remain outside this completeness rule:

- VFX meshes, whose purpose-specific effect materials are validated by the VFX asset tests;
- decal carrier geometry and decal materials;
- strategic/minimap/UI symbol materials;
- explicitly referenced collision-only and selection-only meshes;
- terrain surfaces, which use the dedicated four-layer GPU terrain material path.

## Current Boundary

The pipeline includes production texture masters, shared Directorate materials, BC7 textures, compiled UI skins and [budgeted texture/mesh streaming](adr/DetailAsNeeded.md). Offline mip generation and compression remain compiler responsibilities; runtime streaming consumes those compiled payloads.

Audio uses its [separate playback catalog](SpatialWorldAudio.md). General animation retargeting, a generic editor framework, virtual texturing and final shipping-package optimization remain outside this pipeline's implemented scope. Structural checks do not establish human art or target-hardware performance acceptance.

## Committed Vertical Slice world assets

The first authored world set lives below `assets/source/world/`. It includes eight terrain material slots, nine reusable terrain texture sources, eight decal materials, reusable props, vegetation, four resource-deposit families, reduced LOD meshes, and strategic resource-symbol materials.

The original Base Color sources `texture.world.terrain.dry_dirt`, `texture.world.terrain.cracked_earth`, `texture.world.terrain.rocky_scrub`, and `texture.world.terrain.dark_ash` remain shared across materials. `texture.world.terrain.concrete_base` adds the concrete baseline. Reusable `soil_normal`, `rock_normal`, and `hard_surface_normal` sources provide tangent-space detail families, and `terrain_orm` provides the shared linear ORM baseline. All eight terrain materials therefore expose Base Color, Normal, and ORM through the same runtime material contract.

PNG/TGA authoring inputs compile through the standard deterministic texture pipeline with full mip chains and explicit BaseColor/Normal/ORM usage metadata. Terrain material textures are resolved into shared GPU resources; runtime code never reads editable image or material-source files. CI compiles the source tree into ignored `assets/runtime/` output before the Windows graphics smoke test.

See [World Asset Presentation](WorldAssetPresentation.md) for how stable world asset IDs map to Central Divide presentation data.

## Committed Directorate Vertical Slice unit assets

The first production-oriented gameplay-unit set lives below `assets/source/units/directorate/`. Six unit families provide stable LOD0/LOD1/LOD2 meshes, separate collision assets, runtime materials, strategic-symbol materials, and required gameplay-facing sockets. Rifle Squad and Combat Engineer have models of their own and share one uniform material.

The production units retain their established typed mechanical articulation and VFX sockets. Optional independent rigid clips are available through the [bounded clip contract](RigidClipAssets.md); production unit definitions do not opt into clips automatically.

See [Directorate Unit Assets](DirectorateUnitAssets.md) for the complete unit presentation contract.

## Runtime Qualification

Every successful compiler invocation now performs a second runtime qualification pass. The pass opens every generated payload, decodes texture/material runtime payloads, validates runtime references and LOD chains, records generated asset footprint by type, and reports the largest runtime assets. This catches malformed texture tables, mip ranges, dimensions, or material payloads before packaging.

CI writes the structured result to `artifacts/asset-qualification.json`. See [Asset Performance and Visual Qualification](AssetPerformanceQualification.md) for the complete acceptance and measurement procedure.

## Concept surface and effect completion

At concept-surface integration the catalog contained 324 assets: 158 meshes, 39 textures and 127 materials. Shared concept atlases add component-specific armor, steel, rubber, canvas, sensor glass, warning, wood and foliage colors, plus matching numeric surface ORM. Authored UV seams preserve one material per physical mesh and its LOD identity. World decal and VFX families now have real RGBA texture bindings rather than factor-only colors; the shared materialless decal carrier accepts the externally selected placement material.

`textureEvenPatches` (2-64, base color only) evens out brightness and color patches larger than 1/N of a tiling texture and keeps the average color and all finer detail. The seven terrain textures use 12, which is about 2-3 m of ground. Without it, the painted patches repeat every 24-32 m and form visible rows from far away. Central Divide at 420 m [before](evidence/terrain-patches/central-divide-before.jpg) and [after](evidence/terrain-patches/central-divide-after.jpg). The terrain shader adds its own variation, which does not repeat.

`textureContrast` (0.1 to below 1) keeps only that share of the difference to the average color in a base color texture, or of the slope in a normal map. No texture needs it at the moment.

`textureMaxDimension` optionally bounds the largest offline runtime dimension from 1 to 16384. The compiler repeatedly applies its existing semantic downsampling until the limit is satisfied, then generates the requested mip chain. Aspect ratio follows the existing integer mip reduction. Source images remain editable at their authoring resolution. The setting participates in the source/build hash and invalidates dependent cached output. Compiler version is 1.6.0.

Mesh materials also support finite two-component `uvOffset` (default `[0,0]`). The instance shader samples `uv * uvScale + uvOffset` for all four material channels without enlarging the 112-byte instance stream. Terrain retains its dedicated splatting path. Atlas materials deliberately cap mip depth and inset their UV regions so filtered sampling cannot merge adjacent cells. Transparent object/decal pixels use ordered coverage in the existing depth-tested pass; this is a coverage treatment, not sorted volumetric transparency.

Authored surface, decal and effect layouts and provenance are documented beside their sources. The original terrain material family and procedural strategic/UI glyph contracts remain in use.

Imported glTF mesh exteriors use counterclockwise outward winding. The textured object pipeline selects clockwise-face culling so those exterior surfaces remain visible, while the existing terrain and fallback primitive pipeline conventions remain separate. The graphics API exposes both winding choices explicitly.

## Rigid mechanical mesh authoring

Optional `mechanicalParts` metadata partitions a mesh into at most 32 contiguous
triangle ranges. Each moving range references a validated socket and a preceding
parent, with finite bounded rate/travel. All indices must be covered exactly
once. `build/Author-MechanicalParts.py` follows the production bevel/running-gear
passes and writes sibling `_motion.gltf` files. It verifies component bounds
against the original source before reordering indices. Materials, vertex data,
collision and stable asset IDs remain unchanged. Generated runtime assets are
not source files. See [mechanical motion ownership](adr/BoundedMechanicalMotion.md).

### Battlefield effect materials

Explosion and spark emission multipliers are 0.35 and 0.45 respectively.
Stable VFX IDs, atlas UVs/resolution and material bindings are unchanged;
no new texture residency is introduced. At battlefield-effect integration clean compilation produced
341 runtime assets. See [qualification limits](BattlefieldEffectCatalog.md).

The Command Core family uses `python build/Author-CommandCore.py` and its editable
component kit for deterministic modular and assembled glTF exports. It adds seven
state meshes for a 348-asset catalog; see [Command Core production](CommandCoreProduction.md).
Compile these sources normally; other families retain their existing exporters.

The production tank replaces its four operational mesh sources and adds three
state meshes for a 351-asset catalog (168 meshes, 56 textures, 127 materials).
Its editable kit, deterministic exporter, rigid bindings and native acceptance
limits are documented in [Main Battle Tank production](MainBattleTankProduction.md).

## Modular environment authoring

`build/Author-Settlement.py` writes the houses, fields, vehicles and street objects for
generated maps from `settlement.kit.json`. See [Procedural settlements](ProceduralSettlements.md).

### Ground surfaces

`build/Author-GroundSurfaces.py` writes the seven ground textures in `assets/source/world/textures/terrain/ground` and those of single [climates](MapClimates.md), such as `textures/winter/ground`. It needs Python with NumPy and Pillow. Fixed seeds give the same files every time, and names as arguments limit the run to these textures.

Every surface starts as a height field that repeats without a seam. Color, normals, occlusion and roughness follow from it. The blue channel of the ORM texture holds the height instead of metal, because no ground is metal; the terrain shader uses it to blend materials. `GroundSurfaceTests` checks the seam, the range of the height and that no large patches reveal the repetition.

The Blender masters of the former flat textures stay as saved sources, see [Saved terrain PBR sources](TerrainPbrBlender.md). The game no longer uses them.

### Forest kit

`build/Author-Forest.py` writes the trees, bushes, dead trunks and stumps with all their levels, and the shared leaf pictures for summer, autumn and winter, from `assets/source/world/authoring/forest.kit.json`. It needs Python with NumPy and Pillow. The same recipe always gives the same files. After a change, copy the sizes from `exports.json` to `ForestCatalog.cs`; a test compares both. The leaf pictures compile to 1024 x 1024. Twice that size would leave little room in the limit for pinned models and textures.

A material with `"foliage": true` in its source file is drawn from both sides and cut out by the alpha of its base color. The blue part of its ORM texture says how much of a pixel is leaf, so that light shines through leaves and not through bark. Shadows use the same cut.

A material with `"teamColor": true` is an opaque uniform. The alpha of its base color is the share of the painted color; the rest takes the [color of the side](InfantrySkinAssets.md#uniforms-and-team-color). It cannot be combined with foliage.

### View sheets

A file `*.views.json` describes a sheet with pictures of objects from many directions. The [view cards](Graphics.md#view-cards) of distant trees and houses show them. The file holds the size of a picture in pixels, the number of directions around the object (`yaws`) and of heights (`pitches`), the number of objects side by side (`columns`), the materials that may appear, and the meshes.

- **Textures** name the file as their source, together with `viewsOf`: the material whose colors they show. With `textureUsage` they become the sheet of colors, normals or surface. The alpha of the normals holds the depth.
- **Meshes** name the same file. The mesh with the ID `<object>_lod3` becomes a square that knows its place in the sheet.
- **Materials** of the cards set `"views": true`.

The compiler draws the first reduced form of each object without a graphics card, with 16 samples per pixel, so the result is the same everywhere. The sheets depend on the meshes, materials and textures that they show and are made again when one of them changes. `build/Author-Forest.py` and `build/Author-Settlement.py` write these files.

### Environment kit

`build/Author-EnvironmentKit.py` requires Python with NumPy and reads the editable
`assets/source/world/authoring/environment.kit.json`. `--output` exports in
isolation; `--update-metadata` explicitly refreshes owned mesh definitions.
Twenty High/Reduced visual meshes and two shared proxies add 22 catalog records.
Two ferrous exports replace source paths under existing IDs. At environment-kit
integration the catalog contained 373 assets (190 meshes, 56 textures, 127 materials). Compile with the existing
build/validate integrity modes; generated runtime files remain compiler-owned.
See [source conventions and reproduction](ModularEnvironmentKit.md).

## Operational building authoring

`build/Author-OperationalBuildings.py` reads the editable four-family
`assets/source/buildings/directorate/authoring/operational_buildings.kit.json`.
Python with NumPy is required. `--output` is isolated; `--update-metadata`
explicitly refreshes owned bindings. Forty deterministic one-material glTF
exports replace twelve stable operational LOD source paths and add 28 state
records. Named component hierarchy, bounds/counts/SHA256 and contiguous rigid
ranges remain inspectable in the source/export reports. Generic mesh tools
skip this dedicated source owner. At operational qualification the catalog had 401 assets (218 meshes,
56 textures, 127 materials); no new texture/material family is added.
Compiler build/validate integrity and runtime ownership remain unchanged.
See [production and qualification](OperationalBuildingProduction.md).

## Industrial building authoring

`build/Author-IndustrialBuildings.py` requires Python with NumPy and reads the
five editable `assets/source/buildings/directorate/authoring/*.kit.json` family
recipes. `--output` exports in isolation; repeated `--family` filters ownership.
The 115 validated one-material glTF exports include inspectable component kits,
three completed LODs and eight authorized state assemblies per family. Forty
new state records and fifteen replacement source bindings retain primary/LOD IDs,
shared collision proxies, PBR channels and gameplay footprints.

Historical industrial qualification catalog: 413 assets (230 meshes, 56 textures, 127 materials),
60,212,858 compiled payload bytes. No industrial texture/material is added.
Compiler build/validate modes and runtime ownership remain unchanged.
See [source mapping, reproduction and qualification](IndustrialBuildingProduction.md).

## Logistics building authoring

`python build/Author-LogisticsBuildings.py` reads three editable family recipes
and `authoring/logistics.modules.json`, reusing the existing industrial and
Command Core primitives. `--family` narrows ownership; `--output` supports an
independent byte-identical export. Individual component glTFs carry named ranges
and parent/shared-module inspection metadata. Existing primary IDs, collision
references, material/texture masters and canonical asset compiler are retained.
The general detail authoring pass skips this owned source subtree.

Historical logistics qualification catalog: 437 assets (254 meshes, 56 textures, 127 materials), 61,747,374
compiled payload bytes. Logistics adds 24 mesh state records and no new texture
or material. Static anchors are baked into the source/compiled metadata and do
not own vehicle movement or docking. See
[source mapping, reproduction and qualification](LogisticsBuildingProduction.md).

The integrated operational, industrial and logistics catalog contains 465 assets
(282 meshes, 56 textures and 127 materials). All dedicated source owners and
state mappings are retained. Qualification totals describe recorded revisions.

## Infantry and battlefield source owner

The infantry comes from the [Blender masters of the soldiers](InfantrySkinAssets.md).
`build/Author-InfantryBattlefield.py` reads the editable JSON recipes of vehicle wrecks
and broken infrastructure and exports them as glTFs with inspectable groups. `--output` isolates
byte-identical re-export; `--update-metadata` refreshes owned bindings. Current
integrated catalog: 482 assets (299 meshes, 56 textures, 127 materials). Collision
proxies and PBR masters remain independent; runtime files remain compiler-owned.
See
[source mapping and qualification](InfantryBattlefieldProduction.md).

## Combat and support vehicle source ownership

`build/Author-CombatSupportUnits.py` exports four editable family kits and shared
modules from `assets/source/units/directorate/authoring/` to the dedicated
`sources/combat_support/` subtree. Its 145 glTFs include 119 inspectable modules,
12 LOD meshes, two weapon meshes and 12 state meshes; 26 stable runtime records
resolve these sources. Generic detail/refinement/mechanical passes skip this owner.
The infantry exporter retains vehicle metadata already owned by these kits.

At combat/support qualification the integrated catalog contains 492 assets
(309 meshes, 56 textures, 127 materials), 66,611,751 runtime payload bytes.
Primary IDs, collision references and required gameplay sockets remain unchanged.
The compiler owns runtime output, tangents, container integrity and packaging.
Independent exports are byte-identical; the reproducible runtime-only package
retains all 492 qualified payloads and the manifest byte-for-byte. See
[the scoped source and runtime evidence](CombatSupportUnitProduction.md).

## UI font resources

Bundled UI typography has a reproducible offline atlas, a PNG authoring inspection asset, and embedded precompiled coverage/metrics for early frontend use. Font authoring is never a startup or publish dependency. See [UI typography](UiTypography.md) for provenance, exact resource IDs, the narrow ownership decision and validation commands. Publishing validates the font payload and redistribution notice, and rejects source TTF files in the package.

## Display-referred title images

`textureUsage: displayImage` (runtime usage value 7) identifies a rendered/tone-mapped image
that is displayed directly, rather than sampled as a PBR BaseColor. It requires linear GPU
storage to avoid a second sRGB decode; BC7 with mipmaps is supported. Normal/ORM/control
and BaseColor contracts stay unchanged. The enum addition uses the existing texture payload
layout and manifest integrity contract. The Directorate menu image is an ordinary compiled
asset with source provenance; it is loaded only after the interactive menu has presented.

## Blender surface and LOD preparation

[Bounded surface production](BlenderSurfaceProduction.md) extends the validated Blender importer with explicit per-asset geometry and texture budgets, modifier drafts, PBR inspection and source clones. Existing generators and compiler ownership remain authoritative; no player or publish dependency is added.

## Blender rigid motion metadata

[Mechanical authoring](BlenderMechanicalAuthoring.md) edits the existing typed rigid ranges through validated rest projects and emits static source clones. A separate generated inspection project is compared with actual runtime pose matrices. No generic clip or player-side Blender dependency is introduced.

The Directorate tank now has a saved [Blender production source](BlenderTankProduction.md) and bounded static-vertex export; its compiler inputs remain sealed GLB geometry with the same IDs/materials and rigid motion.

The optional [procedural CPU atlas producer](ProceduralPbrProduction.md) preserves the existing atlas and runtime budgets in isolated, verifiable source generations. Production promotion and art approval remain explicit; see its qualification report.
