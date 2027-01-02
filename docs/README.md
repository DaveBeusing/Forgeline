# Documentation

Use the guide for your task. The [complete catalog](DocumentationIndex.md) lists repository Markdown documents, including decisions, plans and historical evidence.

[Repository overview](../README.md) · [Documentation status](DocumentationStatus.md) · [Writing conventions](DocumentationGuide.md)

## Choose a path

| Task | Start here | Related guides |
| --- | --- | --- |
| Play or configure a match | [Windows client](WindowsClient.md) | [Controls](CameraAndInput.md), [graphics settings](GraphicsQualitySettings.md), [match flow](MatchFlowAndPlayerExperience.md) |
| Build, test or contribute | [Development](Development.md) | [PR versioning](ReleaseVersioning.md), [architecture](Architecture.md), [project context](ProjectContext.md) |
| Run or package a Developer demo | [Developer demo](DeveloperDemoReadme.md) | [Build variants and downloads](Development.md#developer-builds) |
| Select or generate a battlefield | [Seeded skirmish selection](SeededSkirmishSelection.md) | [Generated packages](GeneratedBattlefieldMaps.md), [Central Divide](CentralDivideBattlefield.md), [Split Basin](SplitBasinBattlefield.md) |
| Understand simulation | [Simulation runtime](SimulationRuntime.md) | [ECS](Ecs.md), [jobs](JobSystem.md), [presentation](PresentationExtractionAndDebugging.md), [save/load/replay](SaveLoadReplayAndRecovery.md) |
| Work on rendering | [Graphics](Graphics.md) | [Feature inventory](RendererFeatureInventory.md), [frame composition](RenderPassComposition.md), [scalable rendering](ScalableRendering.md) |
| Author assets | [Asset pipeline](AssetPipeline.md) | [Blender round-trip](BlenderAssetRoundTrip.md), [buildings](DirectorateBuildingAssets.md), [units](DirectorateUnitAssets.md), [adding units](AddingUnits.md), [world assets](WorldAssetPresentation.md) |
| Capture or review results | [Visual review](UiVisualReview.md) | [Windows renderer runbook](WindowsRendererQualification.md), [reference performance](GraphicsReferencePerformance.md), [visual evidence](VisualReferenceEvidence.md) |

## Gameplay systems

| Area | Guides |
| --- | --- |
| World and movement | [Terrain](WorldAndTerrain.md), [navigation](HierarchicalNavigation.md), [steering](GroundMovementAndSteering.md), [flight](AirMovement.md), [ships](ShipMovement.md), [formations](FormationMovementAndGroupOrders.md) |
| Industry and transport | [Construction](BuildingPlacementAndConstruction.md), [production](IndustrialProduction.md), [storage](InventoryAndStorage.md), [power](PowerNetworks.md), [conveyors](BaseConveyorLogistics.md), [cargo](CargoTransportOperations.md) |
| Combat and intelligence | [Combat](CombatExecution.md), [armor](ArmorAndTargetAcquisition.md), [artillery](ArtilleryAndIndirectFire.md), [intelligence](BattlefieldIntelligence.md), [cover](CoverAndVisualOcclusion.md), [opponent](SkirmishOpponent.md), [Front Line matches](FrontLineMatches.md), [Hold the Line](HoldTheLineMatches.md) |
| Commands and operations | [Action menus](WorldAnchoredActionMenus.md), [HUD](HudSurfaceConsolidation.md), [design rules](MilitaryInterface.md), [accessibility](GameplayInputAccessibilityAndQualification.md), [operations](ProductionAndLogisticsOperations.md), [alerts and map](ActionableAlertsAndStrategicMap.md) |
| Audio | [World events](WorldAudioEvents.md), [spatial playback and controls](SpatialWorldAudio.md) |
| Recovery and learning | [Save/load/replay](SaveLoadReplayAndRecovery.md), [guided practice](GuidedStrategyPractice.md), [debrief](AfterActionStrategicDebrief.md) |

## Procedural world pipeline

| Stage | Guide |
| --- | --- |
| Recipe, coordinates and seeded randomness | [Deterministic contracts](DeterministicWorldGeneration.md) |
| Terrain and strategic layout | [Terrain generation](ProceduralTerrain.md), [biomes](BiomeAndEcologyFields.md), [geography](ProceduralStrategicGeography.md), [climates](MapClimates.md), [rivers](GeneratedRivers.md), [coasts](CoastMaps.md), [settlements](ProceduralSettlements.md), [building damage](SettlementBuildingDestruction.md) |
| Presentation | [Terrain materials](BiomeTerrainMaterials.md), [decoration](ChunkDecorationRendering.md) |
| Real geography | [Maps of real places](RealPlaces.md) |
| Package, cache and save identity | [Generated maps](GeneratedBattlefieldMaps.md), [frontend selection](SeededSkirmishSelection.md) |
| Validation | [Procedural qualification](ProceduralMapQualification.md) |

A valid recipe can fail strategic qualification. Generated maps require explicit validation before starting a match.

## Rendering: implementation and acceptance

Current renderer behavior is described in [Graphics](Graphics.md) and the [feature inventory](RendererFeatureInventory.md). The decision records explain [GPU object selection](adr/ObjectsChosenByTheGraphicsCard.md), [occlusion](adr/ObjectsHiddenByOthers.md), [temporal antialiasing](adr/TemporalAntialiasing.md), [memory and uploads](adr/GraphicsMemoryPoolsAndBackgroundUploads.md) and [streamed detail](adr/DetailAsNeeded.md).

Qualification applies to a named source, workload and environment. The older [integrated rendering report](rendering/performance-integration/Qualification.md) retains its CPU-p95 regressions and open gates. [Render-owner telemetry](rendering/render-engine-upgrade/Telemetry.md) describes diagnostic collection; [integration requirements](rendering/qualification/IntegrationRequirements.md) define broader acceptance. Neither a merged feature nor an earlier successful capture qualifies a later build.

## How to read document status

| Kind | Meaning |
| --- | --- |
| Guide or contract | Current workflow or implementation boundary; embedded measurements retain their recorded scope. |
| Runbook | Instructions for validation. |
| Qualification or evidence | Observed results for a named source and environment, including failures, skips and open gates. |
| Architecture decision | Decision and context; related guides describe later changes. |
| Implementation plan | Intended work; consult implementation for completion. |
| Historical proposal | Reference material; [PR versioning](ReleaseVersioning.md) owns the active version policy. |

Use [source precedence](ProjectContext.md#source-precedence) when sources disagree.

## Full documentation catalog

Browse [all documents by topic](DocumentationIndex.md). Keep current instructions in the owning guide and preserve source-specific evidence. See [documentation conventions](DocumentationGuide.md).
