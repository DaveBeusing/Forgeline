<p align="center">
  <img src="assets/source/branding/forgeline/menu/wordmark.svg" alt="FORGELINE emblem" width="68" height="80">
</p>

# FORGELINE

**Build. Supply. Conquer.**

An industrial real-time strategy game where production lines sustain the front line. Build your industry, move physical resources, supply your units and command ground forces — powered by the custom C#/.NET ForgeLine Engine.

**Playable pre-alpha** · Windows x64 · Direct3D 12 · C# / .NET 10

[Gameplay](#gameplay) · [Battlefields](#battlefields) · [Quick start](#quick-start) · [Engine](#forgeline-engine) · [Documentation](docs/README.md)

---

<a id="build-supply-conquer"></a>
<a id="overview"></a>

## Gameplay

<a id="playable-pre-alpha"></a>

Take command of the **Directorate** in skirmishes against a computer opponent.

| Build your industry | Supply the front | Command the battlefield |
| --- | --- | --- |
| Establish production and power networks. | Move physical cargo through conveyors and automated distribution. | Direct ground forces and artillery through fog of war. |

Pause to give orders, save and load your match, replay commands or restart a skirmish.

> [!NOTE]
> **Pre-alpha:** rail gameplay, an interactive map editor, additional factions and multiplayer remain future work.

Performance and visual qualification apply to the source and workload recorded in each report.

## Battlefields

| Map | Size | Guide |
| --- | --- | --- |
| Central Divide, default | 3.072 × 3.072 km | [Scenario](docs/CentralDivideScenario.md) |
| Split Basin | 2.048 × 2.048 km | [Battlefield](docs/SplitBasinBattlefield.md) |
| Cologne, Duisburg-Ruhrort and the Rur reservoir, real places | 4.096 × 4.096 km | [Maps of real places](docs/RealPlaces.md#play-on-a-place) |
| Generated Map, two players | 2.048, 3.072 or 4.096 km square | [Selection and validation](docs/SeededSkirmishSelection.md) |

> [!TIP]
> For generated maps, choose **Validate Map** before **Start**. Loading a generated save requires its exact verified package in the generated-map cache. See [generated-map contracts](docs/GeneratedBattlefieldMaps.md).

<a id="getting-started"></a>

## Quick start

### Requirements

- Windows x64 for the interactive client.
- .NET SDK **10.0.402**, selected exactly by [global.json](global.json), and C# 14.
- PowerShell 7 (`pwsh`) for repository scripts.
- Direct3D 12 graphics with feature level 12.0 and resource binding tier 2.

Blender is required for Blender authoring and export tasks. Packages require the .NET 10 x64 runtime. WARP supports designated functional checks; it does not qualify physical-GPU performance.

### Build and launch

Run from the repository root:

```powershell
pwsh ./build/Start-DevelopmentClient.ps1
```

The launcher builds the **Developer** client, prepares runtime assets and opens the game. In a match, use **Escape → Developer Tools**. The client consumes compiled content; it does not run the asset compiler.

<details>
<summary><strong>Full solution build and tests</strong></summary>

Run from the repository root:

```powershell
dotnet restore ForgeLine.sln
dotnet build ForgeLine.sln --configuration Release --no-restore
pwsh ./build/Validate-ProjectReferences.ps1
pwsh ./build/Build-RuntimeAssets.ps1 -Mode build -NoBuild
dotnet test --solution ForgeLine.sln --configuration Release --no-build --max-parallel-test-modules 1
```

[Development](docs/Development.md) describes the validation workflow and Public/Developer build variants. The required GitHub Actions `build-test` job also runs feature contracts, native/headless checks, recovery, reproducible packaging and a natural terminal match.

</details>

### Essential controls

| Action | Default input |
| --- | --- |
| Select / add / box-select | Left click / <kbd>Shift</kbd> + left click / left drag |
| Move | Right click |
| Pause while giving orders | <kbd>Space</kbd> |
| Pause menu and controls help | <kbd>Esc</kbd> |
| Build / industrial production / unit production | <kbd>B</kbd> / <kbd>P</kbd> / <kbd>U</kbd> |
| Logistics / supply / combat / technology | <kbd>L</kbd> / <kbd>Y</kbd> / <kbd>K</kbd> / <kbd>H</kbd> |
| Situation map / minimap | <kbd>F10</kbd> / <kbd>F11</kbd> |
| Acknowledge warnings / reduced view / hide interface | <kbd>N</kbd> / <kbd>Z</kbd> / <kbd>V</kbd> |
| Statistics overlay | <kbd>F1</kbd> |

Settings supports gameplay rebinding and conflict checks. See [camera and input](docs/CameraAndInput.md).

### Graphics and diagnostics

<details>
<summary><strong>Graphics profiles, startup logs and asset recovery</strong></summary>

Medium is the default graphics profile. Profile changes apply at the next match; display changes use a 15-second confirmation and rollback. See [graphics settings](docs/GraphicsQualitySettings.md).

Startup diagnostics are written under `%LOCALAPPDATA%/FORGELINE/diagnostics`. See [startup diagnostics](docs/StartupDiagnostics.md) and [runtime asset recovery](docs/RuntimeVisualAssetCompatibility.md). `FORGELINE_RUNTIME_ASSETS` selects an explicit runtime asset root; an invalid override fails validation.

</details>

## ForgeLine Engine

<a id="rendering-qualification-status"></a>

The engine uses a fixed-tick simulation targeting 20 Hz, a custom ECS, a worker job scheduler and hierarchical navigation. UI submits validated commands. Rendering consumes copied presentation snapshots. Simulation and headless execution remain independent of graphics and Windows windowing.

The Direct3D 12 renderer includes instancing, GPU object selection and occlusion, terrain, shadows, quality profiles and budgeted asset streaming. Captures use deterministic full-detail and CPU-selection paths. See [Architecture](docs/Architecture.md), [Graphics](docs/Graphics.md) and the [renderer inventory](docs/RendererFeatureInventory.md) for boundaries and limitations.

## Development and validation

<a id="pull-requests-and-versions"></a>

Start from current `master` and use a short-lived branch. A PR carries no version number: the merge into `master` assigns the next PATCH. [PR Versioning](docs/ReleaseVersioning.md) defines the policy.

<a id="headless-recovery-and-packaging-commands"></a>

Public and Developer packages have separate publishers:

```powershell
pwsh ./build/Publish-PreAlpha.ps1 -Configuration Release -VerifyReproducible
pwsh ./build/Publish-DeveloperDemo.ps1 -Configuration Release -VerifyReproducible
```

These create Windows ZIPs with checksums and provenance under `artifacts/prealpha/` and `artifacts/developer-demo/`. Extract the entire game ZIP and run `ForgeLine.Client.exe`. See [Developer demo instructions](docs/DeveloperDemoReadme.md) and [headless execution](docs/Development.md#headless-runtime-and-recovery).

## Repository structure

```text
src/          Engine, game, Windows client and headless host
assets/       Source assets and generated runtime content
tools/        Authoring, asset, shader and map compilers
tests/        Unit, integration and native tests
benchmarks/   ECS, navigation, simulation, logistics and rendering
build/        Build, packaging and validation scripts
docs/         Guides, decisions and qualification records
.github/      CI workflows
```

## Documentation

| Looking for… | Start here |
| --- | --- |
| Guides by task | [Documentation hub](docs/README.md) |
| Local setup and validation | [Development](docs/Development.md) |
| Engine design and boundaries | [Architecture](docs/Architecture.md) |
| Guides, decisions, plans and evidence | [Complete catalog](docs/DocumentationIndex.md) |
| Reviewed source, changes and checks | [Documentation status](docs/DocumentationStatus.md) |
| Documentation maintenance | [Writing conventions](docs/DocumentationGuide.md) |
