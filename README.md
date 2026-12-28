# FORGELINE

FORGELINE is a real-time strategy game built on the custom C#/.NET ForgeLine Engine. Players build industry, transport resources, supply units and command ground forces.

[Quick start](#quick-start) · [Development](docs/Development.md) · [Documentation](docs/README.md)

<a id="build-supply-conquer"></a>
<a id="overview"></a>

## Gameplay

<a id="playable-pre-alpha"></a>

The playable pre-alpha includes the Directorate faction, industrial production, power networks, physical cargo, conveyors, automated distribution, combat, artillery and fog of war. Skirmishes support a computer opponent, pause, save/load, command replay and restart.

Rail gameplay, an interactive map editor, additional factions and multiplayer remain future work. Performance and visual qualification apply to the source and workload recorded in each report.

## Battlefields

| Map | Size | Guide |
| --- | --- | --- |
| Central Divide, default | 3.072 × 3.072 km | [Scenario](docs/CentralDivideScenario.md) |
| Split Basin | 2.048 × 2.048 km | [Battlefield](docs/SplitBasinBattlefield.md) |
| Generated Map, two players | 2.048, 3.072 or 4.096 km square | [Selection and validation](docs/SeededSkirmishSelection.md) |

Generated maps require **Validate Map** before **Start**. Generated saves require their exact verified package in the generated-map cache. See [generated-map contracts](docs/GeneratedBattlefieldMaps.md).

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

For a complete solution build and tests:

```powershell
dotnet restore ForgeLine.sln
dotnet build ForgeLine.sln --configuration Release --no-restore
pwsh ./build/Validate-ProjectReferences.ps1
pwsh ./build/Build-RuntimeAssets.ps1 -Mode build -NoBuild
dotnet test --solution ForgeLine.sln --configuration Release --no-build --max-parallel-test-modules 1
```

[Development](docs/Development.md) describes the validation workflow and Public/Developer build variants. The required GitHub Actions `build-test` job also runs feature contracts, native/headless checks, recovery, reproducible packaging and a natural terminal match.

### Essential controls

| Action | Default input |
| --- | --- |
| Select / add / box-select | Left click / Shift + left click / left drag |
| Move | Right click |
| Pause while giving orders | Space |
| Pause menu and controls help | Escape |
| Build / industrial production / unit production | B / P / U |
| Logistics / supply / combat / technology | L / Y / K / H |
| Strategic overlays | F10 |
| Statistics overlay | F1 |

Settings supports gameplay rebinding and conflict checks. See [camera and input](docs/CameraAndInput.md).

### Graphics and diagnostics

Medium is the default graphics profile. Profile changes apply at the next match; display changes use a 15-second confirmation and rollback. See [graphics settings](docs/GraphicsQualitySettings.md).

Startup diagnostics are written under `%LOCALAPPDATA%/FORGELINE/diagnostics`. See [startup diagnostics](docs/StartupDiagnostics.md) and [runtime asset recovery](docs/RuntimeVisualAssetCompatibility.md). `FORGELINE_RUNTIME_ASSETS` selects an explicit runtime asset root; an invalid override fails validation.

## ForgeLine Engine

<a id="rendering-qualification-status"></a>

The engine uses a fixed-tick simulation targeting 20 Hz, a custom ECS, a worker job scheduler and hierarchical navigation. UI submits validated commands. Rendering consumes copied presentation snapshots. Simulation and headless execution remain independent of graphics and Windows windowing.

The Direct3D 12 renderer includes instancing, GPU object selection and occlusion, terrain, shadows, quality profiles and budgeted asset streaming. Captures use deterministic full-detail and CPU-selection paths. See [Architecture](docs/Architecture.md), [Graphics](docs/Graphics.md) and the [renderer inventory](docs/RendererFeatureInventory.md) for boundaries and limitations.

## Development and validation

<a id="pull-requests-and-versions"></a>

Start from current `master`, use a short-lived branch and prepare one PATCH increment per PR:

```powershell
pwsh ./build/Increment-PrVersion.ps1 -BaseRef origin/master
```

Additional commits and CI reruns do not increment again. [PR Versioning](docs/ReleaseVersioning.md) defines the policy.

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

- [Documentation hub](docs/README.md): guides by task.
- [Complete catalog](docs/DocumentationIndex.md): guides, decisions, plans and evidence.
- [Documentation status](docs/DocumentationStatus.md): reviewed source, changes and checks.
- [Writing conventions](docs/DocumentationGuide.md): maintenance rules.
