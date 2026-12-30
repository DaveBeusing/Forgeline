# RTS Information Layer

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

<details>
<summary>On this page</summary>

- [Purpose](#purpose)
- [Stable UI asset convention](#stable-ui-asset-convention)
- [Resource icons](#resource-icons)
- [Unit and building roles](#unit-and-building-roles)
- [Commands and cursors](#commands-and-cursors)
- [Player action dock](#player-action-dock)
- [Combat group overview](#combat-group-overview)
- [Selection and world markers](#selection-and-world-markers)
- [Selection inspector](#selection-inspector)
- [Health and supply information](#health-and-supply-information)
- [Production status and notifications](#production-status-and-notifications)
- [Minimap model](#minimap-model)
- [Minimap interaction](#minimap-interaction)
- [Fog of war](#fog-of-war)
- [Strategic overlays](#strategic-overlays)
- [Development diagnostic overlays](#development-diagnostic-overlays)
- [Production HUD visual language and readability](#production-hud-visual-language-and-readability)
- [Runtime integration](#runtime-integration)
- [Validation](#validation)
- [Current boundaries](#current-boundaries)
- [Technology progression view](#technology-progression-view)
- [Strategic logistics capacity](#strategic-logistics-capacity)
- [Battlefield status detail](#battlefield-status-detail)

</details>

## Purpose

FORGELINE's initial RTS information layer communicates selection, commands, resource and role identity, supply/readiness, battlefield intelligence, minimap state, and strategic overlays without owning gameplay state.

All information-layer output is presentation-owned. Authoritative selection targets, supply state, health, fuel, ammunition, building state, logistics, navigation, sensors, fog of war, and objectives continue to come from existing game/simulation read models and immutable presentation snapshots.

## Stable UI asset convention

Editable UI semantic assets live below:

```text
assets/source/ui/
```

The initial baseline uses stable `ui.icon.*` identifiers and compiles them through the existing asset pipeline as material assets. This avoids parallel icon copies and keeps color/tint data runtime-resolvable while the current renderer draws compact vector-like glyphs procedurally.

The catalog is centralized in `RtsUiIconCatalog`. Features reference semantic icon kinds rather than file paths.

Current families include:

- raw and processed resource icons;
- unit-role icons;
- building-role icons;
- command icons;
- cursor icons;
- supply-state icons;
- minimap/strategic symbols;
- health/fuel/ammunition/power/alert status icons.

The current asset runtime has no dedicated UI-atlas or vector-icon asset type, so no second atlas format is introduced. A future texture/vector pipeline can replace the visual payload while retaining the stable semantic IDs.

## Resource icons

The semantic resource asset set covers:

- Ferrous Ore;
- Volatiles;
- Silicates;
- Rare Elements;
- Steel;
- Fuel;
- Electronics;
- Ammunition.

The active player resource summary currently exposes Ferrous Ore, Volatiles, Silicates, Steel, Fuel, Electronics, and Ammunition from the authoritative Command Core inventory. Rare Elements remain a valid catalog/resource/icon identity, but the current skirmish starting inventory does not contain an authoritative Rare Elements quantity. The production HUD therefore does not fabricate or display a Rare Elements counter until the active inventory/read model exposes one.

## Unit and building roles

Unit roles currently map existing Directorate content into:

- Infantry;
- Reconnaissance;
- Armor;
- Artillery;
- Logistics;
- Repair/Engineer.

Air-defense presentation is not authored because the current Vertical Slice exposes no dedicated air-defense unit role.

Building roles map existing structures into:

- Command;
- Extraction;
- Processing;
- Factory;
- Storage;
- Supply;
- Power.

The mapping is presentation-only and does not create a second gameplay taxonomy.

## Commands and cursors

The semantic command inventory includes:

- Move;
- Attack;
- Attack Move;
- Stop;
- Hold;
- Patrol;
- Build;
- Repair;
- Supply;
- Cancel.

Icons may exist before a command becomes interactively available. The client exposes only actions supported by current gameplay/read models.

The cursor set includes:

- Default;
- Select;
- Move;
- Attack;
- Attack Move;
- Build;
- Repair;
- Supply;
- Invalid;
- Pan;
- Drag Select.

`RtsCursorResolver` derives the cursor from current presentation interaction state. Building-placement validity and tactical-target validity take precedence over generic movement. Unsupported gameplay actions are never created by cursor selection.

## Player action dock

Current commands use the existing single/group action rings, including available global shortcut actions. The seven domain names remain meaningful without restoring a rectangular dock or global mode bar. [HUD consolidation](HudSurfaceConsolidation.md) owns live surface parity; the former dock mapping is retained below as historical context.

<details>
<summary>Historical rectangular surface and copied-state contract</summary>

The production command surface uses the existing semantic icon catalog but exposes only actions backed by current gameplay/read-model contracts. The seven mode buttons are Build, Process, Units, Logistics, Supply, Combat, and Technology. Semantic Patrol or Repair icons remain available to future UI work, but the dock does not manufacture unsupported gameplay behavior from those assets.

Cards and footer controls render enabled/disabled state from the same model used by pointer/keyboard dispatch. When the immutable action snapshot already knows that a build lacks materials, a recipe or unit lacks inputs, an Attack lacks an identified target, artillery has no ammunition, or there is no active fire mission to cancel, the control is visibly disabled with an explicit reason instead of silently failing.

Build, processing, unit-production, logistics, supply, and combat views use only existing copied read-model values: costs and captured availability; queue/progress/block state; rally presence; stock thresholds/priority/distribution/bottlenecks; cargo lifecycle/wait/failure; supply thresholds/provider/priority; tactical eligibility/order/target counts; and artillery ammunition/range/mission state. Resolved acceptance/rejection remains command feedback, not renderer-owned state.

Pointer hit regions come from the shared DPI-aware ActionDock layout. Cards select context, footer buttons perform the corresponding action/edit operation, and the entire open dock captures pointer input before the world interaction layer.

</details>

## Combat group overview

The player combat-group overview is presentation-owned command organization. `CombatGroupRegistry` provides ten session-scoped local slots and stores only full-generation entity IDs that remain present in the immutable `CombatGroupOperationalSnapshot`. It does not create simulation entities or replace the simulation-owned transient movement/combat groups used to execute orders.

`Ctrl+0..9` assigns the current authorized selection, `0..9` recalls a slot through the existing `SelectionSet`, and `Ctrl+Shift+0..9` clears it. Group input is suppressed while another HUD surface has keyboard capture, during placement/targeting modes, outside active gameplay, or after terminal match state. Plain Shift+digit is not consumed by combat-group logic.

The compact overview occupies the shared `SecondaryView` HUD region and renders assigned groups only. Each visible row identifies the slot/label and valid unit count plus available aggregate Health, Strength, Readiness, Fuel, Ammunition, worst Battlefield Supply state, and common/mixed Formation or Tactical Order state. Active and exactly-selected groups have distinct labels and accents in addition to color.

Maintenance is deliberately absent: the current runtime does not expose an authoritative per-unit Maintenance value. The HUD must not infer one from Health, Supply, Fuel, Ammunition, or Readiness.

Recalling a group only changes the existing selection. All subsequent move, formation, action-dock, tactical, artillery, and minimap commands still expand to the selected entity IDs and cross the normal authoritative command boundary. Per-unit ownership, intelligence, resource, range, movement, and combat validation remains unchanged.

The minimap receives only the active group's already-authorized member IDs and renders the existing selected-group semantic with an additional active bracket. No hidden or hostile entity data is added by combat-group presentation.

## Selection and world markers

World-space information markers supplement the existing selection/input model:

- unit selection rings;
- circular building selection rings; placement footprints retain their construction shape;
- hover highlights;
- tactical target markers;
- invalid-order markers.

Marker shape communicates meaning in addition to tint. Gameplay-critical state therefore does not rely on color alone.

World markers are presentation geometry only and do not alter collision, navigation, command validation, or simulation footprints.

Player-facing world markers use a dedicated gameplay-overlay path rather than the engineering debug buffer. Selection, hover, placement preview, tactical target feedback, and player strategic overlays therefore remain visible when developer diagnostics are disabled. The gameplay world-overlay renderer does not depth-test its line geometry so critical command feedback remains readable over terrain and unit geometry; engineering debug lines keep depth testing enabled.

Picking, hover, selection markers, and renderer culling share the same presentation-bounds calculation. Unit bounds include conservative role-specific expansion for silhouette features such as weapons and sensors, and rotated transforms are converted to world-space axis-aligned bounds consistently. Unit and building selection rings enclose horizontal bounds with padding and sample terrain per vertex, with the visual ground plane as fallback. Their minimum radius follows zoom and DPI. Hover uses broken rings, with additional radial ticks for visible foreign ownership. This keeps interaction geometry aligned with visible objects without changing gameplay authority.

## Selection inspector

Current selection/status details use the shared read-only tooltip and covered group summaries. [Graphical battlefield HUD](GraphicalBattlefieldHud.md) describes current rendering and ownership. The earlier dedicated inspector mapping below is historical.

<details>
<summary>Historical rectangular surface and copied-state contract</summary>

The production selection inspector is a dedicated gameplay HUD surface, separate from world-space selection markers and from engineering diagnostics. Its header uses the stable semantic role icon for a common unit/building identity when available, plus the copied display name and authorized selection count.

For exactly one selected owned entity, the inspector may render Health, supply/Fuel/Ammunition, readiness, power, and current work/progress/block reason from the copied player read model. For multiple entities it renders only count and semantically safe common/generic identity; it does not infer group Health, readiness, supply, or work from the first selected entity.

Selection disappearance requires no presentation history cleanup. If filtering removes the entity because it is destroyed, stale, hidden from the authorized selection path, foreign-owned, or the session/selection is cleared, the following snapshot contains an empty or changed selection summary and the inspector redraws from that state.

</details>

## Health and supply information

Supply-state presentation maps the authoritative `BattlefieldSupplyStatus` values:

- Supplied;
- Low Supply;
- Critical;
- Unsupplied.

Each state has a distinct semantic glyph/label as well as tint.

Health, Fuel, and Ammunition indicators are shown only where the current selection/player read models expose those values. Power status likewise consumes existing building/player read models rather than querying or mutating power simulation from UI code.

## Production status and notifications

`ResourcePowerHudSurface` owns the production top status bar and alert stack. It consumes only the completed-tick `PlayerExperienceSnapshot` published with the presentation snapshot.

The top bar pairs each currently authoritative player resource quantity with its stable semantic icon. Quantities use bounded compact formatting and the bar reduces the visible resource-cell count when the safe area is too narrow, exposing an overflow count rather than drawing outside the HUD region. Power presentation shows generation and demand plus an explicit `STABLE` or `CONSTRAINED` label from the authoritative player power summary.

The notification stack renders the existing causal player alerts for constrained power, blocked production, critical supply, and Command Core damage/destruction. Production-blocked and supply-critical alerts retain their authoritative counts. Severity is communicated through text labels and marker shape as well as color.

The most recent resolved player command is shown through the same production stack as `OK`, `PART`, or `FAIL` feedback with accepted/rejected counts and available construction, placement, logistics, supply, tactical, or artillery failure causes. Visibility is derived from completed simulation ticks and expires after 80 ticks; no wall-clock timer or presentation-owned command history is introduced.

A durable generic attack-history feed remains deferred. Presentation does not synthesize historical attacks by polling current health or transient render state.

## Minimap model

`RtsMinimapModelBuilder` creates a presentation-only minimap model from:

- the current immutable `PresentationSnapshot`;
- faction-bounded `FactionIntelligenceSnapshot`;
- current local selection;
- the canonical world bounds.

Supported strategic symbol classes include:

- friendly unit;
- visible enemy;
- detected contact;
- building;
- command structure;
- resource;
- depot;
- objective;
- selected group;
- attack notification.

Detected contacts use opaque intelligence data. An unidentified contact is not promoted to a live simulation entity ID or hidden transform.

Under the symbols lies a printed chart with relief, woods, water, roads and towns, see [situation map](GraphicalBattlefieldHud.md#situation-map). North, the direction of the larger Z, is at the top.

Minimap coordinates are derived from canonical world bounds. The model never owns movement, objective, resource, or intelligence state.

## Minimap interaction

`RtsMinimapInteractionController` turns the rendered minimap into a presentation-owned RTS control surface without creating a parallel command system. The DPI-aware minimap map rectangle is distinct from the overlay selector and legend regions, and the same geometry is used for hit testing and world-coordinate conversion.

Primary pointer input inside the map recenters the presentation camera; holding and dragging continues to update the camera target. Camera motion never mutates simulation state. Secondary pointer input with a current owned selection creates the existing `MovementOrderRequest`, which continues through the normal client/gateway command path.

When a tactical targeting mode is active, primary minimap clicks reuse the existing tactical request contracts. Direct Attack can resolve only an `Identified` tactical target already present in the intelligence-filtered read model. Detected-only contacts are never promoted to live entity IDs for direct attack. Fire Mission may use the existing opaque `IntelligenceContactKey`; coordinate fire is accepted for submission only when the target terrain cell is currently visible, and simulation performs final validation.

The minimap captures pointer interaction before world selection, placement, movement, or targeting handlers can consume the same gesture. Cursor state communicates pan, move, attack/attack-move, and invalid tactical targets explicitly. Session replacement clears pending minimap interaction state, and terminal match state disables gameplay interaction.

The player-facing selector above the map provides direct access to None, Logistics, Supply, Sensors, Navigation, Power, and All. Repeated LOG selection cycles its Conveyor, Cargo and Field Logistics filters. F10 opens the [situation map](GraphicalBattlefieldHud.md#situation-map).

## Fog of war

Fog presentation follows the intelligence states currently exposed by simulation:

- `Unexplored` -> high-opacity solid cover;
- `Explored` -> lower-opacity hatch treatment;
- `Visible` -> clear.

Detected/identified contact knowledge remains symbol/intelligence metadata rather than inventing additional terrain-visibility states.

Pattern plus opacity is used so visibility state is not communicated by color alone.

## Strategic overlays

`RtsInformationLayerController` owns only presentation enablement. The current strategic overlay cycle is:

```text
None -> Logistics (all) -> Conveyors -> Cargo -> Field Logistics -> Supply -> Sensors -> Navigation -> Power -> All -> None
```

Production strategic overlays consume `StrategicOverlaySnapshot`, a dedicated immutable player-facing contract captured at the completed-tick presentation boundary. The current modes expose:

- Logistics and its network filters: owned known conveyor connections, regional Cargo-road topology and accepted field-service relations, with current capacity facts and explicit unknown observations;
- Supply: owned provider/depot/truck and unit supply state;
- Sensors: owned visual/radar sensor ranges, and how far known air defence reaches: green for own units, red for identified enemies, and a weaker red with `LAST SEEN` when nobody sees the enemy any more. The circle goes when the place is in sight again and empty;
- Navigation: canonical navigation sectors and portals;
- Power: owned generator/consumer state grouped by logical `PowerNetworkId`;
- All: a bounded combination with explicit layer limits to avoid unreadable clutter.

These overlays never become a second authority for logistics, supply, intelligence, navigation, or power. They are independent of the developer-diagnostic master switch and no longer require arbitrary engineering debug snapshots to drive normal player-facing rendering.

Power presentation is explicitly logical. It may group or label generators and consumers by `PowerNetworkId` and show generation, demand, allocation, deficit, powered/brownout/offline state, but it does **not** draw transmission lines between entities because the current simulation does not model a physical transmission topology. A logical network relationship must not be visualized as a fabricated physical cable or route.

## Development diagnostic overlays

Engineering visualization is owned separately from player-facing gameplay presentation.

The developer overlay controller exposes these categories:

- Navigation: ground movement, formations, navigation cells/routes;
- World: construction sites, resource diagnostics, battlefield/crossing diagnostics;
- Logistics: logistics graph, cargo transport, automated distribution, capacity, and battlefield supply;
- Sensors: intelligence cells, contacts, sensors, and metrics;
- Combat: artillery, tactical readiness, resupply decisions, weapon/projectile/impact diagnostics;
- Entities: spatial-grid diagnostics, opponent objectives, entity IDs, and presentation bounds;
- Rendering: renderer-oriented diagnostics such as camera target and terrain chunk visualization.

The master developer switch is disabled by default. F2 toggles that master. Shift+F2 toggles Rendering; Shift+F4 through Shift+F9 toggle Navigation, World, Logistics, Sensors, Combat, and Entities. Shifted shortcuts intentionally do not activate the existing unshifted F4–F8 building-placement shortcuts or the F9 footprint-rotation shortcut.

Disabled categories do not request their simulation debug-capture paths. Rendering-only diagnostics require no simulation debug snapshot. When all developer diagnostics are disabled, the debug draw path collects no primitives and performs no debug line draw call. Shift + F1 development metrics expose gameplay-overlay line count, developer-debug line count, dropped debug lines, and measured developer-overlay CPU submission time.

Render ownership and ordering are explicit: world geometry renders first, depth-tested engineering debug lines render next, player-facing world markers render afterward without depth testing, and screen-space RTS information/UI renders above both. Diagnostic visibility never writes to simulation state.

## Production HUD visual language and readability

`GameplayHudVisualStyle` is the shared in-match visual contract. It centralizes safe-area margins, core panel dimensions, padding/gaps, icon sizes, state-rail and border thickness, progress-bar thickness, panel levels, primary/secondary text, focus treatment, and warning/critical severity colors. Individual HUD surfaces retain RTS-specific composition, but they no longer own unrelated copies of those production measurements.

UI geometry uses a 96-DPI reference scale through `RtsUiLayout.ScaleForDpi`, bounded to avoid pathological sizes. Automated qualification covers 1280×720, 1920×1080, 2560×1440, representative 3440×1440 ultrawide geometry, and higher-DPI values including 144 and 192 DPI. Named regions must remain inside the shared safe area and avoid critical cross-surface overlap.

Interaction meaning is redundant by design:

- selected items use a persistent left rail plus text state;
- hovered and pressed controls use an outline/fill change rather than tint alone;
- disabled controls retain a non-color double-rail treatment and an explicit reason;
- alerts include INFO/WARN/CRIT text, semantic icons, and severity marker geometry;
- supply, technology, power, terminal-result, and fog states retain explicit labels/icons/patterns;
- world selection/target markers use shape and outline semantics.

The visual language favors compact geometric silhouettes, restrained industrial panels, short semantic labels, and function before decoration. This keeps small-size meaning readable across terrain/background variation without making faction or status color the sole carrier of state.

The semantic icon path remains `RtsUiIconCatalog` -> stable `ui.icon.*` ID -> `RuntimeUiIconPalette` material lookup plus the existing procedural glyph. Runtime palette resolution is centralized and cached rather than duplicated per HUD renderer. The current asset runtime still has no dedicated UI atlas/vector type, so this pass deliberately does not introduce an ad-hoc parallel format.

## Runtime integration

The Windows client composes the information layer after immutable presentation extraction. It consumes current interaction state, selection, player experience, intelligence, and debug/read-model snapshots.

The layer does not add simulation systems and does not require the headless runtime to reference UI or graphics.

## Validation

Automated coverage includes:

- compile/load validation for all stable UI semantic assets;
- uniqueness and semantic mapping of icon IDs;
- cursor lookup precedence;
- DPI scaling bounds;
- supply-state icon mapping;
- fog pattern/opacity mapping;
- minimap symbol mapping;
- opaque detected-contact handling;
- selection/target/invalid marker generation;
- minimap coordinate conversion, camera jump/drag, pointer capture, and command submission;
- direct-attack intelligence filtering and opaque detected-contact fire missions;
- strategic-overlay selector and keyboard cycling including Power;
- player-facing strategic overlay extraction independent of development debug capture;
- logical power-network presentation without fabricated physical links;
- bounded All-overlay layering;
- client/render integration through the standard Windows smoke path.

The complete source-asset count includes the UI semantic material assets and is validated by the existing asset-pipeline test suite.

## Current boundaries

The production HUD visual/readability pass is implemented for the current milestone, but authored shipping art remains intentionally separate from the runtime contract. The following remain outside this baseline:

- a dedicated compiler/runtime UI atlas or vector-icon representation;
- localization and final shipping typography;
- a complete production technology content tree beyond the current architecture-validation set;
- new gameplay systems created solely for UI;
- unsupported Patrol/Repair gameplay behavior.

Future authored icon or typography work must preserve stable semantic IDs, use the normal asset compiler/runtime catalog, and preserve the simulation/presentation boundary.

## Technology progression view

The player action snapshot includes immutable technology action read models captured at the completed simulation tick. Each entry exposes its stable technology identity, domain, phase, prerequisite completion, physical resource costs and captured availability, required facility, current/required power fraction, research progress, active request identity, capability unlock references, and one explicit state: available, locked, blocked, researching, or completed.

The technology view is presentation-only. Start and cancel interactions are translated into `PlayerActionRequest` values and routed through the existing player command gateway. Technology simulation remains authoritative and runs in the fixed-tick Production phase. Rendering never consumes materials, advances research, or grants capabilities.

Blocked causes are carried semantically rather than inferred from color. Current causes include unmet prerequisite, missing facility, missing inventory, missing materials, insufficient power, already completed, invalid technology, and another active research request. The HUD prints concise text labels for those causes alongside domain/phase, facility, power, costs, prerequisite completion, and progress.

The initial capability hook is exercised by Combat Engineer production, which requires the Field Engineering capability unlocked by Industrial Standardization. Unit-production validation checks the authoritative capability state independently of the HUD.

Selection marquee and short-lived order markers follow the frame-owned interaction contract in [Selection and Command Interaction](SelectionAndCommandInteraction.md). Player world lines use bounded reusable screen-expanded geometry with soft alpha edges; the marquee uses clipped fill plus contrast outlines. These visuals do not certify authoritative command acceptance.

The information renderer rebuilds minimap symbols, selection/group membership and fog cells in render-owner scratch collections. Each update clears prior contents while retaining capacity, including across session replacement. Borrowed frame lists are consumed immediately by that renderer and never published. The public `RtsMinimapModelBuilder.Build` still returns an owned immutable copy for external callers; both paths use the same mapping rules. See [Interaction qualification](InteractionQualification.md) for state/display coverage and the warm allocation guard.

## Strategic logistics capacity

See [Strategic logistics capacity](StrategicLogisticsCapacity.md) for LOG filtering, authorized Operations focus and the distinct meanings of output, buffers and scheduled load.

## Battlefield status detail

Owned strength, suppression, resupply and artillery mission causes extend the current inspector and Supply/All overlays. See [Battlefield status readability](BattlefieldStatusReadability.md) for symbol semantics, density limits and visibility gates.
