# Graphical battlefield HUD

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

The player HUD contains the status strip, page keys, warnings, crew display, minimap, guidance, assigned-group overview, Operations and the existing single/group
action rings. The rectangular ActionBar/Action Dock, global mode bar, contextual
command band and SelectionPanel/selection inspector have been removed from
render composition, pointer capture and layout. They have no hidden hit targets
or reserved rectangles. See [parity and current qualification](HudSurfaceConsolidation.md).

Selection release opens existing ring categories. B/P/U/L/Y/K/H open Build,
Process, Units, Logistics, Supply, Combat and Technology in the same ring.
Without an owned selection, existing global shortcuts open a ring for the copied
available global actions; no new key binding is introduced. Mouse item release
executes its existing action once. Parameters, Next item, Back and paging retain
the established request/controller semantics. Missing sectors, center and gaps
remain world input. Central outside dismissal preserves the original world gesture.

<details>
<summary>On this page</summary>

- [Command station](#command-station)
- [Crew display](#crew-display)
- [Aiming](#aiming)
- [Situation map](#situation-map)
- [Selection and result information](#selection-and-result-information)
- [Shared responsive layout](#shared-responsive-layout)
- [Rendering and asset ownership](#rendering-and-asset-ownership)
- [Historical resource qualification](#historical-resource-qualification)
- [Subsequent economic content integration](#subsequent-economic-content-integration)
- [Subsequent tactical integration](#subsequent-tactical-integration)

</details>

## Command station

![Before and after](evidence/command-station/before-after.png)

Every kind of information has a fixed place, as at the crew station of a vehicle. [German](evidence/command-station/german.png), [200 % size](evidence/command-station/german-200-percent.png), [reduced view](evidence/command-station/reduced.png).

| Place | Content | Input |
| :--- | :--- | :--- |
| Status strip, top | Time, seven resources with trend, energy, units without supplies, goal | Click opens Operations, as before |
| Page keys, left edge | Production, Supply, Facilities, Reports | Click opens a page, a second click closes it |
| Warnings, upper right | See [warning panel](ActionableAlertsAndStrategicMap.md#warning-panel) | Show, details, acknowledge |
| Game speed, top centre | Four steps | As before |
| Selection, bottom centre | See [crew display](#crew-display) | None, clicks there do not reach the world |
| Groups, lower left | Assigned groups with condition, fuel and ammunition | As before |
| Minimap, lower right | Map with chart, grid and one layer, eight layer keys in two rows | As before; F10 opens the [situation map](#situation-map) |

- **Trends** compare the visible amounts over the last ten seconds. A resource gets the caution mark when it is empty or will be within 60 seconds.
- **Goal** shows only what the own side knows about the enemy command core: not found, found, or its condition while it is in sight.
- **Views**: Z changes to the reduced view with warnings and the fields that need attention. V hides every panel and map symbol; selection marks, orders and the action ring stay. The same key brings everything back, and a line names it for four seconds. Building and the end of a match switch back to the full interface. All three keys can be rebound; a saved binding that already uses one keeps it.
- **Coverage**: at most 22 % at 1920 × 1080 with all warnings and groups and no open page. The strip takes at most 15 % of the height and changes to two rows on narrow screens and large sizes. At large sizes an open page covers the groups.
- **Words**: `HudText` turns the fixed labels of the read models into words for the player, in English and German, from `HudText.resx` and `HudText.de.resx`. A label without its own entry is read part by part. A test fails if a label of the read models has no words or if an internal term appears.

The action ring, the hover card and the cards of the first steps use the same words.

## Crew display

![Tank without a line of fire, rifle squad, carrier with two squads, howitzer, vehicle factory and a mixed group](evidence/crew-display/german.png)

The selected unit or building appears at the bottom centre, as its crew sees it. [Whole screen with 43 units](evidence/crew-display/group.png).

- **Drawing**: vehicles and buildings from above, front at the top. The turret turns as in the world. The bars and numbers around a vehicle are its armour at the front, the sides and the rear; a thicker bar is stronger. A squad shows every soldier: white is unhurt, yellow is wounded and filled up to the strength that is left, dark has fallen.
- **Status line**: what the weapon or the facility does now. If it does nothing, the line says why. The reasons for not firing are those of [FireStatusSnapshot](CombatOrdersAndReadiness.md), so they are the same as beside the pointer.
- **Readouts**: up to eight, each with a caption, a value and a bar if the value has a limit. Weapons show shots, reload and range, trucks their load, drones their flight time, their teams the drones that are left, jammers their range, unarmed units their sight and speed, buildings energy, stock, orders and progress.
- **Carriers** name the squads inside and how many soldiers of each still stand.
- **Several units** become a table by type with the mean condition, shots and fuel. A mark on the bar shows the weakest unit of the selection. The table has at most six lines; the last one counts the rest, and the type with the weakest unit always keeps its line.
- **Size**: 780 × 154 at 1920 × 1080. Beside an open page it moves to the right, and it leaves the screen if there is no readable room. The reduced and the hidden view do not show it.

`CrewDetail` copies the values once per tick for a single own selection, `CrewDisplay` makes the words, and `CrewDisplaySurface` draws them. A new unit or building needs its drawing: run `build/Author-UnitPlans.py`, which reads the types and sizes from the game code and renders the models from above, and then `build/Author-UiAtlas.py`. `CrewDisplayTests` fail if a type has no complete display.

## Aiming

![A tank aims at an infantry fighting vehicle](evidence/target-marks/attack.png)

![Fire mission close to an own squad, German](evidence/target-marks/fire-mission-german.png)

With armed units selected, a panel beside the pointer says what they would do to an identified enemy. It takes the place of the usual tooltip and comes without a delay while the player picks a target.

- **Distance** from the closest unit.
- **Side that is hit**: front, side, rear or top of the armour, for most of the units.
- **Cover**: how much of the damage a trench, a house or other cover takes away.
- **Line of fire**: clear or blocked. The line is only examined once nothing else keeps the unit from firing; then the note below names the reason and what helps.
- **Effect**: high from 70 % of the damage of the weapon, reduced from 30 %, otherwise hardly any. It is the next hit where both sides stand now, summed over at most 32 units.

`ShotForecaster` asks `HitDamageRules`, the same code with which the simulation resolves a hit, so there is no second formula. `AimTests` fire every tested case and compare.

A fire mission has its own panel, see [Artillery and Indirect Fire](ArtilleryAndIndirectFire.md). While the player picks a target or a place, rings show how far up to six selected weapons reach. Short strokes point into the ground that they cover, and the inner ring is the ground that is too close.

Marks in the world, each with its own shape:

| Mark | Meaning |
| --- | --- |
| four corners, white | the enemy under the pointer |
| small arrow below, red | a target of the selected units |
| diamond with open sides, yellow | a target that got out of sight, where it was seen last, for 10 seconds |
| cross with an open middle | hit |
| stroke that turns back at a line, yellow | the shot bounced off: less than a tenth of the damage got through |
| small ring | miss |
| cross in a ring, red | destroyed |

Only selected units get marks, at most 24 targets and 24 results. Results stay for 1.2 seconds and only appear where the own side sees the ground. `AimCapture` reads nothing about an enemy that is not identified in this tick. A lost target keeps its place and its time whatever it does out of sight.

## Action ring and hover card

![Before on the left, now on the right](evidence/action-ring/before-after.png)

German: [1280 × 720 at 200 %](evidence/action-ring/german-720p.jpg), [3840 × 2160 at 200 %](evidence/action-ring/german-4k.jpg). [Marks on snow and sand](evidence/action-ring/marks-winter-desert.jpg), [pointers](evidence/action-ring/pointers.png), [orders for drones, jammers and air defence](evidence/action-ring/new-orders-german.jpg).

- **Ring**: every sector has the sign of its order, one or two words and its key. The sign is the same in the ring, at the pointer and in the hover card. The states are those of the [soft keys](MilitaryInterface.md#soft-keys-and-states); a blocked sector is darker and names its reason in yellow, and the hover card says what helps.
- **Short words**: `Ring.<label>` in `HudText.resx` holds a shorter word where the label does not fit. A soft hyphen marks where a long word may break. `RadialActionLayoutTests` fail if a word does not fit.
- **Hover card**: a title with its sign, the values as caption and number, then the reason or the next step. A missing amount stands beside the needed one.
- **Orders on the ground**: all lines have a dark edge, so they stay readable on snow, sand and grass. A target is a small square in four corners, and an open diamond shows where the way goes on after it. With more than 12 units the lines to the targets are faint and the targets stay strong.
- **Colours**: `RtsSelectionVisualStyle` holds the colours of all marks in the world. `SelectionMarkerTests` check a contrast of at least 3:1 between mark and edge or ground on seven grounds.
- **Pointer**: thirteen forms. A squad that may enter a carrier or a position shows the sign for entering, a fire mission the sign for an area.

A new order needs a line in `OrderSigns` and, if no sign fits, a drawing in `build/Author-MapSymbols.py`.

## Situation map

![Situation map with a town, an attack, a front and reports](evidence/situation-map/situation-map.jpg)

F10 opens the map on the whole screen. The match goes on. [German at 1280 × 720](evidence/situation-map/german-720p.jpg), [German at 3840 × 2160](evidence/situation-map/german-4k.jpg).

| Input | Effect |
| :--- | :--- |
| 1 to 9, or a click on a layer | Shows or hides the layer. The choice stays until the match ends. |
| Up, Down or the mouse wheel | Selects a report |
| Enter, or a click on a report | Moves the camera to its place and closes the map |
| Click on the map | Moves the camera there and closes the map |
| F10 or Escape | Closes the map |

| Layer | Content |
| :--- | :--- |
| 1 Units | Own units and what is known of the enemy, combined where they are close. An old report has only an outline and shows its age. |
| 2 Supply | Transport routes and the range of depots, a cross for units without supplies |
| 3 Energy | Facilities in the network, a cross without power |
| 4 Sight | Range of eyes and radar |
| 5 Movement | An arrow for an attack, a dashed way for a march and a line with teeth for a defence. The time is the arrival of the last unit at full speed. |
| 6 Front | [Sectors and front line](ActionableAlertsAndStrategicMap.md#front-line-and-sector-states) |
| 7 Fire areas | Where own artillery and suppressing fire is ordered to hit, and smoke |
| 8 Obstacles | Minefields and wire that the player knows |
| 9 Objectives | Command cores, deposits and houses that can be held |

All layers alone: [Central Divide](evidence/situation-map/layers-central-divide.jpg), [Split Basin](evidence/situation-map/layers-split-basin.jpg), [Central Divide with towns](evidence/situation-map/layers-central-divide-settled.jpg), in the order of the keys.

- **Reports** list the warnings first, then what is seen now, then what was seen before with the latest at the top. Equal contacts in one square share a line. Old reports are grey, and a contact that is not identified is only called a movement.
- **Balance of forces** counts own units and the enemy units that are known. The note below says so.
- **Chart**: `MapChart` paints relief, contour lines, woods, water, roads, fields and houses once for each match, in the background and only from the public data of the map. It says nothing about the enemy. The minimap uses a smaller sheet with wider roads and without contour lines.
- **Grid**: `MapGrid` names the squares on both maps, in the warnings, in the reports and in the fire mission panel. A1 is the north-west corner. North is towards smaller Z, as in the air attack warnings and in names such as North Bridge. With east on the right, nothing on the maps is mirrored against the view. The view starts towards the south-east, so its outline points to the lower right.
- **Cost**: `SituationSnapshot` collects orders and fire only while the map is open, and only the data of the shown layers is requested.

![Minimap before, now, and with all layers](evidence/situation-map/minimap-before-after.png)

## Selection and result information

The existing noninteractive tooltip beside an open ring carries authorized copied
single-selection identity, count, health, supply/Fuel/Ammunition, readiness, power,
work/block reason and inventory. Group status uses the cached selected-group
aggregate: total/live/combat counts, eight type counts, covered means, damaged and
unsupplied counts and current formation. Missing coverage says UNAVAILABLE.
Exact accepted/rejected counts and the last authoritative result remain visible.
Keyboard invocation exposes the same status without requiring a pointer position.
Hovering a sector replaces status with its existing action explanation after the
175 ms delay. Closing the logical ring immediately removes its status tooltip.

Tooltips retain session, tick, full entity generation, selection revision and menu
revision guards. They never capture input or mutate simulation. Held gestures,
dragging, placement/targeting and modal state suppress them. Notifications retain
the existing authoritative feedback lifetime; intent is distinct from execution.

## Shared responsive layout

`GameplayHudLayout.ContractVersion` is 5. Its published persistent bounds are
`SafeArea`, `TopStatusBar`, `AlertStack`, `Minimap` and `SecondaryView`.
`PageKeyColumn`, `PageArea` and `GameSpeedBounds` follow from them, and `For(view)` removes what a view leaves out.
Warnings begin one capped physical-pixel `Gap` below the status strip and
fit above the minimap. Their bounds do not change with ring open/close state.
Guidance and the open page use the column beside the page keys; group overview and Operations entry use the
remaining left column. Operations owns its own panel/control geometry. The
minimap retains its own map and selector geometry. Ring placement considers the
remaining published obstacles and the actual translated onboarding panel/tab.

`ResourceStripLayout` divides the strip into fields for 1440 design units in one row or 760 in two rows. All seven resources remain visible. DPI and UI scale are
resolved once; clients below 320 by 240 expose no input geometry. Resize, focus,
session and layout changes invalidate retained gestures. Normal HUD has no
FPS/SIM/TPS reservation; F2 and Shift+F1 remain unchanged diagnostics.

## Rendering and asset ownership

`GameplayHudRenderer` composes `ResourcePowerHudSurface`, `PlayerActionRingHudSurface`,
`RtsInformationHudSurface`, `WorldHoverTooltipSurface` and `OperationsHudSurface`.
`PlayerActionRingHudRenderer` retains the existing ring skin and motion policy.
Its geometry buffer is bounded at 4,096 vertices (previous combined renderer:
262,144). Its skin prepares eight icon quads, with no unused panel or portrait
batch. Other owners retain the compiled assets they actually use.

`HudOverlayPrimitives` owns shared overlay shaders and fallback glyphs formerly
nested inside the inspector. `SelectionInspectorHudModel` remains a semantic
status/icon model used by copied tooltips; it is not a rendered inspector.
`GameplayHudSkin` prepares compiled atlas resources on the render owner and
records bounded batches without source-asset discovery during gameplay.
Missing required production assets fail preparation explicitly. Resource/glyph
counters remain collected independently of diagnostic visibility.

Existing 150 ms ring alpha tracks retain fixed geometry. Logical close releases
capture immediately; reduced motion and Low/fallback settle directly. Current
qualification is separate from the source-bound historical measurements below.

## Historical resource qualification

At the initial integration, five participating owners shared a single core page, two icon pages and four
portrait pages per device/catalog signature: 28 MiB total atlas residency. A
frontend holding the same core lease does not duplicate that page. Each owner
uses a bounded recording batch: five core batches at 1,024 quads, two icon batches
at 256 quads, one portrait batch at 64 quads. Thirty-two prepared upload buffers
reserve 4,374,528 bytes in total; no per-frame growth is allowed. The default
`UiSkinBatch` capacity and its existing overflow behavior remain unchanged for
other consumers.

`GameplayHudSkinDiagnostics` deduplicates atlas residency by group, sums buffer
and draw/vertex/upload counters, and records only the surfaces actually rendered
in the current frame. Missing snapshots clear current counters. Empty or invalid
selection clears its own queued skin commands. Glyph counters remain separate.
Missing required production sprites/pages fail preparation explicitly; partial
resources and previously prepared surfaces are disposed. Bootstrap and debug
devices without a production catalog remain independent. There is no silent
production-art substitution or successful readiness report after preparation
failure.

See [qualification](GraphicalBattlefieldHudQualification.md) for exact source,
checks, immutable captures, measured costs and remaining acceptance gates.

## Subsequent economic content integration

[Production cards, operations and alerts](GraphicalProductionAndOperations.md) now use the existing shared skin. The eight-batch figures above describe initial 0.1.377 integration; that economic integration prepared twelve batches / 48 buffers / 5,603,328 bytes with the same 28 MiB shared pages. The linked [economic qualification](GraphicalProductionAndOperationsQualification.md) supplies current source-bound coverage; earlier qualification remains historical evidence.

## Subsequent tactical integration

[Map/cursor/world consumers](GraphicalTacticalInterface.md) now share the same pages. The later tactical integration recorded 13 batches / 52 buffers / 8,749,056 reserved upload bytes; the increase is bounded information-symbol recording capacity. Historical HUD/economic evidence retains its original source and figures.
