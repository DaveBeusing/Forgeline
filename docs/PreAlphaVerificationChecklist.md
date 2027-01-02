# Pre-Alpha Verification Checklist

## Native UI acceptance

- [ ] Run named frontend/HUD captures from the packaged exact source/runtime, following [UI review](UiVisualReview.md).
- [ ] Retain before/after manifests, original native PNGs, region changes and reviewer decisions; no automatic golden update.
- [ ] Complete physical 1080p/1440p/4K, DPI/scale, keyboard/pointer, localization and color-vision review.
- [ ] Record structural, GPU budget and human visual/live-motion outcomes separately. Software CI does not qualify physical monitors.

## Purpose

Use this checklist to qualify a FORGELINE Windows x64 pre-alpha package before it is shared outside the development environment.

The packaged build is the qualification target. Do not substitute a repository-local `dotnet run` result for package validation.

## Build and Package

- [ ] Restore succeeds with the SDK pinned by `global.json`.
- [ ] Project-reference validation passes.
- [ ] Release build succeeds without repository-caused warnings or errors.
- [ ] Canonical map compilation and qualification pass.
- [ ] Runtime asset compilation and strict size/hash/manifest qualification pass.
- [ ] `build/Test-RuntimeAssetPipeline.ps1` passes separate-process locking, terminated-writer recovery and source-less validation.
- [ ] `build/Publish-PreAlpha.ps1 -VerifyReproducible` succeeds.
- [ ] Two independent publish passes produce identical SHA-256 manifests.
- [ ] `FORGELINE-<build-version>-win-x64.zip` is produced.
- [ ] The archive contains the client executable, qualified manifest-listed runtime assets, runtime notices, README, this checklist, and `manifest.sha256`.
- [ ] Package provenance records the qualified runtime content signature/compiler version, and copied asset size/hash matches the built/tested root.
- [ ] No asset definitions, raw mesh/texture sources, compiler, encoder dependency, lock or temporary file is shipped.

## Windows Application Identity

- [ ] Published EXE resource assertion matches every canonical icon frame.
- [ ] Bootstrap/menu/gameplay show the same icon in title bar, taskbar and Alt+Tab.
- [ ] Explorer and new/pinned shortcuts target the current installation.
- [ ] Native icon assignment survives minimize/restore and mixed-DPI monitor movement.
- [ ] Record manual shell results separately from resource tests; diagnose stale shortcut/icon caches before blaming embedding.
- [ ] Higher-resolution artwork approval is recorded if new source frames are introduced.

See [Windows application branding](WindowsApplicationBranding.md) for the source, tests and remaining artwork limits.

## Fresh-Install Launch

- [ ] Extract or copy the publish output to a clean directory outside the repository.
- [ ] Start `ForgeLine.Client.exe` from that directory.
- [ ] The application creates its settings file under the current user's Local Application Data folder.
- [ ] Missing settings do not block startup.
- [ ] Malformed settings are quarantined and replaced by validated defaults.
- [ ] The match setup screen is shown before normal gameplay begins.
- [ ] No repository-relative source asset or AssetCompiler executable is required after runtime assets have been packaged.
- [ ] Missing/corrupt deployment manifests and required payloads fail visibly and in diagnostics; player mode never compiles or repairs them.

## Match Setup and Lifecycle

- [ ] Setup identifies Central Divide as the current map.
- [ ] Setup identifies Directorate as the local faction.
- [ ] Setup identifies the Directorate computer opponent.
- [ ] Enter starts the match.
- [ ] Starting or restoring a match visibly presents the loading surface before gameplay appears.
- [ ] Escape exits from setup.
- [ ] Space stops and resumes time without a menu; the PAUSED banner does not cover the battlefield.
- [ ] Move, attack, build, production and logistics orders given while paused take effect after resuming; failed ones are reported.
- [ ] I/O and the speed buttons select 0.5x to 4x; audio, effects and camera stay usable at 4x, and camera speed does not change.
- [ ] At 2x and 4x, a critical alert returns the game to 1x unless the setting is off.
- [ ] Achieved speed at 4x is recorded on both authored maps on the reference machine.
- [ ] Units behind trees and buildings show their team color; hidden enemies outside current identification never do.
- [ ] Selected and hovered units, and members of a hovered group card, have an outline of constant width at all zooms.
- [ ] Unit highlights All, Selected only and Off work with every team color and with high contrast.
- [ ] Before/after captures at three zooms and the highlight cost at 1080p Medium are recorded on the reference machine.
- [ ] Escape opens the pause menu, also while time is already stopped, and closing it returns to the previous state.
- [ ] Return to Menu tears down the active session and restores a responsive main menu without terminating or faulting the client.
- [ ] A second match can be started after returning to the main menu.
- [ ] Minimize pauses simulation without busy-spinning.
- [ ] Restore resumes according to the explicit pause state.
- [ ] A terminal result freezes normal gameplay ticks.
- [ ] R starts a fresh session after a terminal result.
- [ ] Escape acknowledges and exits a terminal session without an additional gameplay tick.

## Input, Camera, and Help

- [ ] F1 opens readable controls on its first press; F1/F12 toggle, Escape and Back close. Holding or repeating the help key does not reopen it.
- [ ] Escape closes help without opening pause; help pauses gameplay and preserves the current selection.
- [ ] While help is visible, camera, selection, building placement, orders, formation and overlay shortcuts do not act on the world. Closing help with held movement keys or mouse buttons requires release before a new action.
- [ ] A/Left and the left edge move the view left, D/Right and the right edge move right, W/Up and S/Down stay correctly oriented, before and after camera rotation.
- [ ] Repeat pan checks at 60 and 144 Hz, resized/windowed/borderless modes and 100/150/200 percent DPI. All ten controls rows and Back remain visible at each configured UI scale.
- [ ] Leaving the client viewport stops edge pan; re-entering does not jump a drag. Wheel-up zooms in and wheel-down zooms out; neither crosses configured zoom limits or leaks through a captured HUD surface.
- [ ] Zoom from the closest view to the whole map and back on the largest map, at 16:9 and 21:9: no loading screen, cut, flickering surfaces or popping terrain tiles. Trees, rocks and shadows fade gradually.
- [ ] In the overview, symbols for units, convoys, buildings and contacts are readable over the muted terrain, at 100% and 200% display scaling. Groups split while zooming in without flickering. Click, Shift+click and box select the members, and move and attack orders reach them.
- [ ] Change the pitch with R/F, then zoom: the change stays as an offset. Home returns to the normal pitch.
- [ ] Open help during left selection drag, minimap drag, middle camera drag and building placement; close after releasing outside the window or alt-tabbing. No gesture resumes and no unintended order is submitted.
- [ ] Shift + F1 toggles metrics during gameplay. F1 opens help even with onboarding disabled.
- [ ] Camera pan bindings match the persisted settings.
- [ ] Alternate camera bindings remain functional.
- [ ] Rotation and pitch bindings match the persisted settings.
- [ ] Middle-mouse drag pan and mouse-wheel zoom remain functional.
- [ ] Edge scrolling follows the persisted setting.
- [ ] Camera pan speed follows the validated multiplier.
- [ ] Invalid or conflicting primary camera bindings are rejected during settings load and recover to defaults.
- [ ] Focus loss clears held input and does not leave camera movement stuck.

## Core RTS Interaction

- [ ] Left click selects an owned visible entity.
- [ ] Shift + left click changes multi-selection.
- [ ] Left-drag performs box selection.
- [ ] Right click submits movement through the simulation command path.
- [ ] B exposes construction.
- [ ] P exposes industrial processing.
- [ ] U exposes unit production.
- [ ] L exposes logistics controls.
- [ ] Y exposes battlefield supply controls.
- [ ] K exposes tactical combat controls.
- [ ] F10 opens the situation map; 1 to 9 switch its layers, a click on a report or a place moves the camera there, Escape or F10 closes it.
- [ ] The front layer names each sector and its state, and shows no enemy that was never scouted.
- [ ] F11 toggles the minimap.
- [ ] J keeps the camera on moving selected units without visible steps; J again or panning ends it.
- [ ] Command acceptance and rejection remain visible to the player.

## Minimal Onboarding

- [ ] Help explains camera movement, zoom, rotation, and pitch.
- [ ] Help explains selection and movement.
- [ ] Help directs the player to construction.
- [ ] Help directs the player to processing and unit production.
- [ ] Help directs the player to logistics and battlefield supply.
- [ ] Help directs the player to tactical combat.
- [ ] Help states the current victory objective: destroy the enemy Command Core.
- [ ] A new player can reach the complete Build-Supply-Conquer loop without external developer instructions.

## Readability and Accessibility

- [ ] Player-critical state is expressed with text or symbols and does not rely on color alone.
- [ ] Setup, pause, help, alerts, supply state, and terminal result remain understandable in grayscale.
- [ ] Overlay text remains readable at UI scale 0.75, 1.0, 1.25, 1.5, and 2.0.
- [ ] The client remains usable at 100%, 125%, 150%, and 200% Windows DPI scaling.
- [ ] Window resize does not clip the essential setup, pause, or help affordances.
- [ ] Keyboard-only access is available for setup start/exit, pause/resume, and help.

## Failure and Recovery

- [ ] Invalid settings recover to defaults and preserve the invalid file for diagnosis.
- [ ] Client-level unhandled failures create a diagnostic report under Local Application Data.
- [ ] The failure report includes timestamp, build version, runtime/OS information, and exception details.
- [ ] Simulation and render owner failures still propagate to the platform owner.
- [ ] Save/load/replay recovery smoke validation passes.

## Automated Validation

- [ ] Client settings validation/recovery tests pass.
- [ ] Existing input tests pass.
- [ ] Existing camera tests pass.
- [ ] Existing lifecycle and client execution-owner tests pass.
- [ ] Existing DPI/window tests pass.
- [ ] Complete solution tests pass.
- [ ] Packaged client smoke test passes from the publish directory.
- [ ] Headless diagnostics and 10,000-entity smoke tests pass.
- [ ] Canonical 80,000-tick terminal-match validation passes.

## Full Match Acceptance

- [ ] Launch from a clean published package.
- [ ] Start the match from setup.
- [ ] Complete camera/selection/movement interaction.
- [ ] Construct and power additional industry.
- [ ] Process physical resources.
- [ ] Produce combat and logistics units.
- [ ] Maintain battlefield supply.
- [ ] Scout and engage the opponent.
- [ ] Destroy the opposing Command Core through normal combat.
- [ ] Confirm that the terminal result is clear.
- [ ] Restart once and verify that no prior session state survives.
- [ ] Exit cleanly.

## Gameplay HUD and runtime metrics qualification

- [ ] Start a skirmish with development metrics hidden. Resources/power, empty-selection guidance, contextual commands, minimap and real alerts appear. Select a unit and a factory; inspector and production/supply actions reflect their actual state. F1/F12 and pause remain modal; Shift + F1 does not toggle the gameplay HUD.
- [ ] At 800×600, 1280×720, 1920×1080 and ultrawide, repeat with 100/150/200% DPI and user UI scale. FPS/SIM remain within top-right margins, separate from resources and alerts, without covering command buttons.
- [ ] Click the metric readout and adjacent gap, then action buttons and the minimap. Metrics/gap pass through to the world; buttons and enabled minimap consume their interactions without duplicate world selection/orders.
- [ ] At 60/144 Hz and with changing render load, FPS follows successful presentations; SIM reports observed ticks per second, independent of FPS and cumulative tick index. Values warm up over 750 ms and update at that cadence; compare with a non-default tick-rate test session where available.
- [ ] Pause/resume, alt-tab, minimize/restore, resize and move between monitors with different DPI. Resume starts a fresh sample window; unavailable rates show a dash and paused/terminal simulation does not retain a running TPS value. Modal menus retain priority over gameplay surfaces.
- [ ] Restart and return to the menu, then start again. No previous match values or input capture persist; initial snapshot/player-data waiting state has no fabricated resources or actions.

## Selection and order feedback qualification

- [ ] Select one vehicle and a large building: circular rings enclose each visual footprint and remain ground-aligned across slopes, camera yaw/pitch and near/far zoom. Construction/collision footprints retain their shapes.
- [ ] Compare solid selected rings with broken hover rings. Visible foreign ownership has radial ticks and a distinct color; hidden objects cannot be hovered or marked.
- [ ] Drag in all four directions at 60/144 Hz, resize, and repeat at 100/150/200% DPI with raised UI scale. A faint fill and contrasting outline follow the pointer every rendered frame and match projected-center selection.
- [ ] Test short clicks, threshold jitter, returning to the press point after crossing the threshold, and Shift click/box toggling.
- [ ] Start/release over the HUD, enter placement or help during a drag, leave the viewport and alt-tab. No ghost marquee, selection change, duplicate placement click or world order follows cancellation.
- [ ] Right-click a valid movement destination and an invalid terrain location. Use existing Attack, AttackMove, Retreat and FireMission targeting. Circle/cross, attack inner circle and invalid X/cursor agree with the mode and expire after 0.8 seconds; authoritative HUD results remain separate.
- [ ] Select 1,000 entities where practical and inspect player overlay CPU time, one draw batch and dropped-line counters. The automated structural budget covers 24,000 ring segments; interactive timing remains hardware-specific.

## Battlefield and combat qualification

Run these on the reference machine from the package. Every item names the guide with the expected result.

**Frame rate and memory**

- [ ] A 30-minute match with 200 units per side at Medium and 1080p keeps the frame p95 at or below 16.7 ms and p99 at or below 25 ms. The tick p99 stays at or below 50 ms.
- [ ] The same match with 40 more units in the air on each side (`-AirUnitsPerSide 40`) keeps the same limits for frame p95 and tick p99 at Medium, and is recorded at Low and High.
- [ ] The same match at Low and High is recorded with memory, video memory and the longest frame, see [Visual budgets](VisualBudgets.md).
- [ ] The passes that are still without a measurement on real hardware have one: large smoke, fire and impacts, breakable scenery, craters and wrecks, soldiers, ground cover and water.

**Destruction and traces**

- [ ] A tank presses down fences, hedges, parked cars and small trees, and shells fell large trees. Everything lies there after looking away and after loading a save, see [Breakable scenery](BreakableScenery.md).
- [ ] Houses show their damage and collapse. Craters, burnt ground and wrecks stay for the whole match. A wreck burns, smokes and rusts, see [Combat and industrial rendering](CombatIndustrialRendering.md).
- [ ] Traces of a fight that nobody has seen do not appear before a unit looks at the place.

**Cover and towns**

- [ ] Infantry takes cover behind walls, hedges and wrecks, occupies a house and can be driven out of it. Walls stop direct fire.
- [ ] The cover preview matches the place where the soldiers end up.

**Units**

- [ ] Every unit beats and loses to somebody at equal cost. The [table of duels](UnitDuels.md) belongs to the values of this build.
- [ ] Soldiers move, crawl, take cover, fall and are carried without sliding feet. Vehicles pitch when they brake and their tracks follow the ground.
- [ ] Medics, engineers, transports, drones, mortars and missile carriers each do their job once in a match.

**Maps and modes**

- [ ] Temperate, autumn, winter and desert maps are played in clear daylight, at dusk and at night. Units stay readable in each of them.
- [ ] The settings of the map generator change the map as they say. The same seed gives the same map on another machine.
- [ ] Hold the line and the front mode each run to their end, against each of the four commanders.
