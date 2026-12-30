# Gameplay Input and Visual Qualification

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

Own single selections use [world anchored action rings](WorldAnchoredActionMenus.md). Click/release selects an object and opens categories. Existing category keys reopen its ring. The rectangular mode bar and inspector are removed. Click an item to act; use Parameters and Next item for pre-activation editing, queue cancellation and existing setting shortcuts. The inner hole, empty sectors and gaps remain world input. Outside click and Escape dismiss centrally; targeting uses the next world click once. Group tools use the same ring, and copied selection/group status appears in its read-only tooltip.

Gameplay shortcuts share `GameplayBindingRegistry` in the input boundary. The registry captures immutable keys, captions and cached English fallback prompts; the platform now recognizes every Latin letter. Camera mapping stays in the existing `RtsCameraBindings` contract and is consulted for conflicts. Selection, navigation and commands still use the existing presentation controllers and authoritative request gateway.

<details>
<summary>On this page</summary>

- [Editing and migration](#editing-and-migration)
- [Prompts and feedback](#prompts-and-feedback)
- [Automated fixtures and profiling](#automated-fixtures-and-profiling)
- [Native and manual acceptance](#native-and-manual-acceptance)
- [Nonmodal gameplay menus](#nonmodal-gameplay-menus)
- [Logistics setup](#logistics-setup)
- [Contextual keyboard ownership](#contextual-keyboard-ownership)
- [Direct tactical shortcuts and command acknowledgement](#direct-tactical-shortcuts-and-command-acknowledgement)

</details>

## Editing and migration

Open Settings from the main menu or Pause → Settings. Up/Down moves focus, Left/Right selects GAMEPLAY ACTION or changes GAMEPLAY KEY, and Enter/APPLY saves. The key row scrolls into the existing seven-row viewport. Pointer adjustment uses those same visible row identities. The editor shows each candidate, including a rejected candidate and its reason; rejection leaves the valid draft unchanged and disables APPLY. Move to another candidate or action to resolve it. A gameplay binding change uses the existing settings restart path before starting a match. ESC/BACK discards unsaved edits. During a paused match, binding changes are saved for the next match; the active controllers retain their current mapping.

The original action categories and menu controls remain configurable: seven action modes, next item, two setting cycles, decrease/increase, activate/cancel job, base focus, formation, strategic layer, minimap, pause (stops time, without a menu), slower/faster game, five building shortcuts and placement rotation. Current defaults are B/P/U/L/Y/K/H, Tab/T/M/Left/Right/Enter/C, Home/F10/F11/Space, I/O for slower/faster and Delete for demolition. A saved binding that already uses I or O keeps the key; the speed action is then unbound until it is assigned. Formation and direct building/rotation shortcuts are unbound by default; F3–F9 are retired. Unknown/numeric undefined keys, duplicate actions, duplicate command keys, modifier keys, control-group digits and reserved help/developer/cancel keys are rejected. Assignment to a conflicting camera key is rejected for global actions. Menu-only keys intentionally replace camera navigation while a ring owns keyboard focus; global mode keys stay distinct from menu editing keys.

Escape cancellation/pause, mouse selection/targeting, Shift selection/repeat placement, Ctrl/digit group actions, modified developer/guide shortcuts and terminal R restart are fixed entries in the registry. They remain discoverable but are not arbitrary chord/mouse rebinding features. Camera drag and movement continue to use their existing settings.

Schema 1 migrates to schema 2 with default gameplay mappings and the saved camera/display values intact. Legacy camera mappings take priority over conflicting default global gameplay keys: the gameplay prompt says CAMERA KEY and that shortcut is suppressed until rebound. The saved camera is never rewritten to resolve a conflict. Invalid gameplay data alone is quarantined and recovered with an explanatory message while camera/display values survive. Malformed base settings retain the existing full-file quarantine/recovery policy. Settings application also preserves unrelated exposure/splash values.

## Prompts and feedback

Ring items, controls help, onboarding, placement/production explanations, hover hints, formation and map hints read the session registry. Captions and combined prompts are retained, not formatted during every HUD rebuild. The current UI language is English; the fallback prompt catalog is the shared source for key substitution, without claiming additional language packs. Supported Windows logical-key captions describe the key actually routed by the platform.

Ring sectors retain the existing hover/pressed fills, disabled labels and shortcut prompts. Their tooltips preserve actual disabled/pending reasons. Accepted/partial/rejected feedback continues to use authoritative result text and counts. Escape closes the complete transient menu stack before Pause and submits no request. Targeting/placement cancellation retains its existing controls and preview clearing; local intent remains separate from accepted execution.

Short key taps are consumed once. Resize, session replacement, focus loss and modal suppression consume retained edges; held keys must be physically released before a fresh activation. Existing pointer ownership, minimap targeting, selection identity and intelligence masking remain intact.

## Automated fixtures and profiling

`GameplayUiFixtureTests` checks 135 ring geometry combinations: 1024×720, 16:9, 16:10, ultrawide and 4K, 96/144/192 DPI, UI scale .75/1/2, long labels, focus/hover/press, missing materials, pending, accepted/rejected results and closed cancellation state. One renderer is reused across the matrix to exercise state/display rebuilding and avoid repeated large buffer setup. The fixture collection runs separately from concurrent tests so setup/render exports do not overlap allocation-sensitive measurements. The current `action-ring-geometry.json` fixture records vertex counts and SHA-256 geometry hashes for sector positions and state colors. Native text and status/privacy are checked separately. Accepted/rejected feedback belongs to notifications and the status tooltip; it does not recolor unrelated ring sectors. Repeat rendering must match and all coordinates must remain finite inside the viewport. These are native renderer geometry contracts, not arbitrary-terrain contrast or screenshot acceptance.

Run the presentation tests normally to compare the checked-in fixture. For deliberate review, set `FORGELINE_UI_FIXTURE_BASELINE` to an explicit replacement file and `FORGELINE_UI_VISUAL_OUTPUT` to an explicit preview directory. Only reviewed replacements should enter source control. The latter exports SVGs built from the renderer's triangles; they exclude native textures, terrain and GPU rasterization. Clear those environment variables before validating the committed fixture. Existing display/minimap/intelligence and client journey suites remain gates.

Run `--gameplay-ui-hotpaths artifacts/gameplay-ui-hotpaths.json` through the Rendering benchmark host with `DOTNET_TieredCompilation=0`, restoring the prior environment value afterwards. The fixed compilation policy matches the alert/map qualification and does not change the client runtime. The 120 cases cross five display profiles, three scales, 1/1000 owned markers and four interaction states. After 128 warmups, 256 samples measure full HUD/input rebuilding, glyph vertices, managed allocation and actual vertex-data upload requests. Warm allocation must be zero. Requested upload bytes/calls describe the CPU submission payload; the null graphics backend does not time GPU transfers, driver waits or Present. CPU percentiles are observations, not portable timing limits. Existing interaction/hover/allocation checks remain unchanged.

## Native and manual acceptance

Run the repo-defined Release Windows window-mode qualification with 1,000 stress instances, isolated settings and the unchanged production asset report. Record actual viewport/DPI, submitted/presented frames, HUD vertices, binding failures, texture/descriptor lifetime budgets, optional debug-layer availability and whole-frame CPU/GPU timing. Whole-frame GPU milliseconds do not isolate HUD upload cost or establish steady-state FPS.

For manual acceptance, use the same deterministic match, camera/zoom and selected objects in windowed and borderless mode. Capture native screenshots for: normal and remapped controls help; keyboard-only Settings with a camera conflict; focused/hovered/pressed/disabled/pending cards; accepted/partial/rejected and local cancellation messages; operations and strategic-map overlays over bright terrain, dark vegetation and dense markers. Compare 16:9/16:10/ultrawide/4K, .75–2 UI scale, small viewports and long labels. Record screenshot names, build, real viewport/DPI, bindings, terrain and window mode alongside each image. SVG fixture previews do not replace this evidence.

Also exercise save/load/restart, alt-tab/held inputs, moving between monitors, help/pause, tactical/minimap capture and sustained high-load CPU/GPU/upload timings on the target refresh rates. Record failed or unexecuted items explicitly. No automated geometry or startup check alone qualifies these live monitor, terrain, framebuffer or performance acceptance items.

## Nonmodal gameplay menus

`TransientHudMenuController` coordinates the existing action rings and Operations before
controller actions and world input. A world-origin press dismisses every transient
menu, then the original retained input reaches the existing selection, move,
placement or targeting owner exactly once. No synthetic event is injected.
Selection and target intent are not menu state. Right click during placement or
targeting cancels that intent and is reserved from movement on the same frame.

Only published, present ring sectors (including disabled sectors) own menu input.
Centers, gaps, tethers, absent sectors and the former rectangular panel areas do not.
The visible Operations information panel deliberately owns its entire background
so its readable content cannot conceal a world command. Status, minimap, alerts,
onboarding retain their independent input owners; selection status is read-only.

Menu-origin gestures retain ownership through release outside the panel. A brief
press/release outside cancels before UI activation. A ring action validates its original item and menu identity on release. Closing is logical and
immediate: animation opacity never adds capture. Escape closes the whole transient
stack before target cancellation or Pause; true modal/settings/display states keep
priority. Focus loss, display/layout, selection identity and session transitions
clear transient ownership and cancel retained gestures. Ring keyboard focus applies
only over its controls, leaving free-world camera input available.

Later context/ring menus register `ITransientHudMenu` with this coordinator (four
bounded registration slots). `ContainsControl` reports actual visible input regions,
including disabled controls, excluding centers, gaps and decorative connectors.
`Dismiss` must clear the complete nested stack, hover, press, tooltips and focus
idempotently. Closed or visually fading menus return `IsOpen == false`; their
activation path still requires a fresh gesture. Registration lasts for one match.

[Executed interaction qualification](NonModalHudQualification.md) records the
source identity, sequence tests and remaining native/human acceptance.

## Logistics setup

The existing LOGISTICS navigation, activation and decrease/increase bindings also operate INPUTS cards and USE INPUTS. Preview prepares additional-step thresholds; APPLY POLICY submits each resource separately. No new fixed key is introduced. Ring, mouse and remapped keyboard paths retain the shared selection/session guards. See [Logistics setup and operation](LogisticsSetup.md) for the complete first refill sequence.

Current removed-surface layout, interaction and native evidence is recorded in
[HUD surface consolidation](HudSurfaceConsolidation.md#integrated-qualification-19-october-2026).
Earlier dock/inspector measurements on this page remain historical.

## Contextual keyboard ownership

Global action categories use the active `GameplayBindingRegistry`: B / P / U / L / Y / K / H (or saved valid remaps) open the corresponding copied action-ring category at the last currently valid client pointer position. No valid pointer inside the HUD safe area means no menu opens and a guidance message is issued; no synthetic world entity or viewport-center anchor is created. Without an authorized selected owner, selection-dependent controls render a disabled `No target` sector with the reason to select a building or unit. Global construction/technology items still use existing authorized action snapshots and request dispatch.

Context arbitration is modal/help/settings/pause suppression first, then active building placement, then a genuinely paginated radial item/group level, and then camera. While placing, Q is a 90-degree counterclockwise turn and E a clockwise turn; the existing remapped F9 compatibility key remains clockwise. Placement orientation and authoritative preview-revision checks use the same four `BuildingOrientation` states. While a paginated radial page is open, Q moves backward and E forward by one real four-item page, clamped at the first and last page; an unpaged root does not own Q/E. On dismissal, camera rotation again uses the unchanged stored camera bindings. A keydown/key-up gesture cannot dispatch to both the ring/placement and camera. Release suppression, modal ownership and target validity remain unchanged.

## Direct tactical shortcuts and command acknowledgement

Settings → Bindings includes ATTACK, ATTACK MOVE, STOP, HOLD POSITION, RETREAT,
FIRE MISSION, CANCEL FIRE MISSION, RETREAT TO RECOVERY, SUPPRESS AREA and PROTECT. These additional actions
start unbound so existing saved command and camera assignments remain valid.
Assign a free key through the existing GAMEPLAY ACTION / GAMEPLAY KEY rows. Existing
conflict checks, persistence and next-match application apply. The key list's DEFAULT
entry removes only the selected override; APPLY saves the reset, and BACK discards it.
A reset that collides with another assignment is rejected without changing the draft.

Direct tactical keys use the same copied selection, eligibility and pending checks
and the same request factories as the tactical ring. They do not add a command bus
or change stance, queue, navigation or simulation behavior. Modified direct shortcuts
are ignored, including modifiers released before the next input frame. One frame can
produce at most one panel request; held/retained keys and simultaneous clicks cannot
produce a second activation. Bound direct keys appear on tactical ring items; unbound
items retain the K / Tab / Enter workflow using the current category/navigation bindings.

Move remains right click. Shift + right click appends; Ctrl + right click patrols;
Ctrl + Shift + right click extends an existing patrol. Attack and Attack Move can be
appended by holding Shift at the resolving world click. The existing LOGISTICS repair
cards submit paid bridge repair through the authoritative command boundary; there is
no new generic repair or rally command. Construction continues through BUILD and the
existing location/material preview, repeat, rotation, cancellation and result owner.

Targeting consumes the original world-press position and captured Shift exactly once.
The click that opens a targeting mode, a press over captured UI, missing/outdated action
snapshots and focus/session changes cannot become deferred world commands. Escape and
right click cancel local targeting without submitting a simulation request. The existing
short-lived feedback surface acknowledges cancellation; F1 developer ownership is unchanged.

Move, minimap movement and resolved tactical target markers display PENDING while the
host/gateway processes the request. The marker becomes ACCEPTED, PARTIAL or REJECTED only
for its matching simulation session and correlation ID. Full/stopping host boundaries and
gateway rejections resolve to REJECTED; an earlier command's delayed response cannot recolor
a newer marker. A bounded 128-result scratch handles a result drained before its receipt,
matching the existing gateway outstanding limit. A final marker lasts 0.8 seconds; pending
markers remain until the outcome or an existing lifecycle cancellation. Labels, the hollow pending square and the invalid symbol supplement color. Acceptance means the order was admitted, not that
movement, damage or a queued leg has completed. Exact rejection reasons/counts remain in
the existing authoritative notification/status surface.

Regression coverage includes remapped/menu parity, reset isolation, blocked and brief
modifier gestures, retained click origin, captured UI transitions, stale action data,
session/correlation mismatch, early results, partial acceptance and admission rejection.
Native Windows interaction/terrain/DPI acceptance remains a separate gate; no screenshot
or performance baseline is implicitly approved by these source-level cases.

[Executed command input qualification](CommandInputQualification.md) records the build, selected tests, native captures and remaining acceptance gates.
