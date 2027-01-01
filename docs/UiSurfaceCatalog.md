# Player interface surface catalog

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

Every surface of the interface: who draws it, where its place comes from, and which of the 104 reference states show it. The look follows the [military interface](MilitaryInterface.md).

<details>
<summary>On this page</summary>

- [Pictures of all states](#pictures-of-all-states)
- [Menus](#menus)
- [Battlefield](#battlefield)
- [World and separate paths](#world-and-separate-paths)
- [Checks](#checks)
- [Maintenance](#maintenance)

</details>

## Pictures of all states

The names stand above each picture and belong to `UiReferenceScenario`. The values are invented, the drawing code is the one of the game. The plain background keeps the world out of the picture.

| Group | English | German |
| :--- | :--- | :--- |
| Menus, loading, new game, saves | [picture](evidence/interface-review/1-menus-english.jpg) | [picture](evidence/interface-review/1-menus-german.jpg) |
| Settings and controls | [picture](evidence/interface-review/2-settings-english.jpg) | [picture](evidence/interface-review/2-settings-german.jpg) |
| Status strip, warnings, pause, contacts | [picture](evidence/interface-review/3-status-and-warnings-english.jpg) | [picture](evidence/interface-review/3-status-and-warnings-german.jpg) |
| Crew display, groups, aiming, hover card | [picture](evidence/interface-review/4-crew-display-and-groups-english.jpg) | [picture](evidence/interface-review/4-crew-display-and-groups-german.jpg) |
| Orders for production, logistics, supply, technology | [picture](evidence/interface-review/5-orders-english.jpg) | [picture](evidence/interface-review/5-orders-german.jpg) |
| Action ring, list of units | [picture](evidence/interface-review/6-action-ring-english.jpg) | [picture](evidence/interface-review/6-action-ring-german.jpg) |
| First steps | [picture](evidence/interface-review/7-first-steps-english.jpg) | [picture](evidence/interface-review/7-first-steps-german.jpg) |
| Operations, rules, templates, production overview | [picture](evidence/interface-review/8-pages-english.jpg) | [picture](evidence/interface-review/8-pages-german.jpg) |
| Situation map, report after the match, event log | [picture](evidence/interface-review/9-map-and-report-english.jpg) | [picture](evidence/interface-review/9-map-and-report-german.jpg) |

![Status strip, warnings, pause and contacts](evidence/interface-review/3-status-and-warnings-english.jpg)

## Menus

`FrontendOverlayRenderer` draws all pages from the prepared skin. `FrontendGeometry` holds the places for drawing and for clicks, `FrontendInteraction` the input. See [graphical frontend](GraphicalFrontend.md).

| Surface | Place | States |
| :--- | :--- | :--- |
| Main menu with the newest save | `Navigation`, `MenuRow`, `MenuInfo` | `Menu`, `MenuFocus`, `MenuHover`, `MenuPressed`, `MenuDisabled`, `MenuReveal` |
| Pause | `PauseBackdrop`, `MenuRow` | `Pause` |
| Loading, cancelling, failure | `Details`, `Info` | `Loading`, `LoadingError` |
| New game with map sheet and situation | `DetailRow`, `MapPreview`, `Info` | `NewGame` |
| Load game | `DetailRow`, `Info` | `LoadGame`, `LoadEmpty`, `LoadBroken` |
| Settings with four sections, also from the pause | `SettingsTab`, `DetailLabel`, `DetailValue`, `Decrease`, `Increase` | `SettingsGeneral`, `SettingsGraphics`, `SettingsAudio`, `SettingsBindings`, `BindingConflict`, `DisplayTrial`, `SettingsLong`, `PauseSettings` |
| Controls | `DetailRow`, `DetailScroll` | `Controls`, `ControlsLong` |
| Credits | `Details` | `Credits` |

## Battlefield

`GameplayHudRenderer` draws these surfaces in the order of the table. A later one covers an earlier one, so the action ring and its words lie above the signs of the units. See [graphical battlefield HUD](GraphicalBattlefieldHud.md).

| Surface | Owner | Place | States |
| :--- | :--- | :--- | :--- |
| Marks of the operations page in the world | `OperationsWorldOverlaySurface` | Projected from the world | `Operations` |
| Status strip | `ResourcePowerHudSurface` | `TopStatusBar`, `ResourceStripLayout` | `ResourcePressure`, `LowPower`, `SupplyCritical`, `ResourceUnknown`, `MissingPlayerData` |
| Warnings and advice | `ResourcePowerHudSurface` | `AlertStack`, `ActionableAlertLayout` | `NotificationsCollapsed`, `NotificationsExpanded`, `QueueBlocked` |
| Crew display | `CrewDisplaySurface` | `CrewBounds`, `CrewDisplayLayout` | `SelectionUnit`, `SelectionBuilding`, `SelectionEmpty`, `SelectionLongName`, `MixedSelection`, `SelectedGroup` |
| Minimap with eight layer keys and its key | `RtsInformationHudSurface` | `Minimap`, `RtsMinimapInteractionLayout` | `MinimapStrategic`, `Contacts` |
| Groups | `RtsInformationHudSurface` | `SecondaryView`, `CombatGroupCardLayout` | `GroupSummary` |
| First steps | `RtsInformationHudSurface` | `GameplayGuidanceLayout` | `Onboarding` and the seven steps of closing and opening |
| Game speed, pause with planned orders | `RtsInformationHudSurface` | `GameSpeedBounds`, `PausedBannerBounds` | `PlanningPause` |
| Situation map | `RtsInformationHudSurface` | `SituationMapLayout` | `SituationMap` |
| Marks of units and targets | `RtsInformationHudSurface` | Projected from the world | `Targeting`, `Contacts` |
| Action ring with production, stock, supply, orders, technology | `PlayerActionRingHudSurface` | `RadialActionLayout` | All `Ring…`, `GroupRing…`, `Dock…`, `Technology…`, `Logistics…`, `ProductionQueue`, `SupplyPolicy` |
| Line for the running order | `SelectedUnitOrderStatusSurface` | Beside the unit | `SelectionUnit` |
| Hover card | `WorldHoverTooltipSurface` | `HoverTooltipPlacement` | `GameplayTooltip`, `RingTooltip`, `DockQueueTooltip`, `DockTechnologyTooltip`, `LogisticsPolicyTooltip` |
| Expected effect of a shot | `AimReadoutSurface` | `HoverTooltipPlacement` | `Targeting` |
| Page keys and pages | `OperationsHudSurface` | `PageKey`, `OperationsLayout`, `OperationsRulePanelLayout`, `GlobalProductionLayout` | `Operations…`, `NotificationDetails`, `PolicyTemplates`, `ProductionOverview` |
| List of the units of a factory | `OperationsHudSurface` | `UnitMenuLayout` | `UnitMenu`, `UnitMenuValues`, `RingUnits` |
| Report after the match | `OperationsHudSurface` | `MatchDebriefLayout` | `MatchReport`, `MatchReportLog` |

`World` is the scene without any interface and has no picture here.

## World and separate paths

| Surface | Owner | Why it is separate |
| :--- | :--- | :--- |
| Selection, drag box, orders, building preview | `RtsInformationOverlayRenderer`, placement controller | Follows real sizes and places in the world |
| Mouse pointer | `TacticalCursorSet`, Windows | Drawn by the system without delay |
| Frame rate and developer displays | `ResourcePowerHudSurface`, `DevelopmentOverlayRenderer`, `NavigationDiagnosticsHudSurface` | Must work without the skin |
| Window before the skin is ready, failure at the start | `WindowsBootstrapSurface`, drawing with plain fields and the built-in letters | Must work when an asset is missing |
| Studio picture and brand | `StudioSplashVideoRenderer`, `FrontendBrandMark` | Own artwork |

## Checks

| Check | How |
| :--- | :--- |
| No text below 14 pixels at 1080p and none cut off | `InterfaceTextTests` draws all states and looks at every line: English and German at 1920 × 1080; German also at 1280 × 720, 3440 × 1440, 3840 × 2160 with 200 %, and 1920 × 1080 with 150 %. At 720p only cut text counts. Seven states with invented overlong names may end with dots |
| No new memory per frame | `InterfaceTextTests` draws every state repeatedly at 2560 × 1440 and allows 0 bytes |
| One palette | All colours of the interface come from `ForgeLineUiPalette`. Only the tiles of the resources, the grey option for the sides, the replacement symbols of the start and the developer displays have their own |
| Colour blindness and grey | `build/Inspect-MilitaryInterfaceColors.py` in CI. Where colours come close, the shape differs |
| Reduced motion | `UiMotionTests` and `GameplayGuidanceInteractionTests` |

The time of the graphics card for the interface at 1440p in the large battle has not been measured on the reference computer yet (issue #827). The limit is 1.0 ms.

To draw the pictures again, set `FORGELINE_INTERFACE_PICTURES` to an empty folder and run `InterfaceTextTests`. `FORGELINE_INTERFACE_COST` names a file for bytes, processor time and corner points of every state.

## Maintenance

A new surface or state needs an entry in `UiReferenceScenario`, its data in `UiReferenceStates` or `UiReferenceView`, a line on this page and new pictures. A test that draws the states picks it up by itself.
