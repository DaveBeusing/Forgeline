# Windows Client

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

<details>
<summary>On this page</summary>

- [Purpose](#purpose)
- [Platform Boundary](#platform-boundary)
- [Startup Flow](#startup-flow)
- [Message Loop](#message-loop)
- [Window Events](#window-events)
- [DPI Behavior](#dpi-behavior)
- [Window Modes](#window-modes)
- [Window Mode Qualification](#window-mode-qualification)
- [Native Graphics Target](#native-graphics-target)
- [Shutdown Lifecycle](#shutdown-lifecycle)
- [Pre-Alpha Frontend](#pre-alpha-frontend)
- [Launch](#launch)
- [Match HUD](#match-hud)
- [Bounded Smoke Validation](#bounded-smoke-validation)
- [Clean Playable Match Composition](#clean-playable-match-composition)
- [Execution owners](#execution-owners)
  - [Selected combat-group ring](#selected-combat-group-ring)
- [Optional operations surface](#optional-operations-surface)
- [Alert and strategic-layer controls](#alert-and-strategic-layer-controls)
- [Adaptive frontend geometry](#adaptive-frontend-geometry)
- [Static cinematic menu presentation](#static-cinematic-menu-presentation)
- [Nonmodal gameplay menus](#nonmodal-gameplay-menus)
- [Minimap display lifecycle](#minimap-display-lifecycle)
- [Context-specific gameplay shortcuts](#context-specific-gameplay-shortcuts)

</details>

## Purpose

`ForgeLine.Client` is the interactive Windows x64 host. It owns the native application lifecycle, Direct3D 12 graphics foundation, RTS input/camera stack, presentation extraction, rendering, and real-time frame pacing without introducing Win32 or D3D12 details into world, simulation, or game rules.

Authoritative match composition is owned by `MatchRuntime` in `ForgeLine.Game`. The client creates that shared runtime with the `Gameplay` profile, Player 1 explicitly human-controlled, Player 2 computer-controlled, and a host-owned `JobScheduler`. It then adds only presentation/platform concerns around the shared simulation.

The client consumes the platform input stream through `ForgeLine.Input` and updates the presentation-only RTS camera and interaction controllers on the platform owner. A dedicated simulation owner advances the fixed-tick runtime and publishes immutable snapshots; a dedicated render owner consumes the latest complete snapshot and renders the authoritative skirmish together with depth-tested chunked terrain. RTS selection, movement commands, hierarchical navigation, shared-route formation movement, and the integrated tactical systems are active development capabilities. Synthetic render instances are opt-in through `--render-stress`, are created after gameplay runtime construction, and therefore do not participate in the authoritative starting navigation obstacle set. Production unit art, the final RTS combat-command UI, and audio playback remain deferred.

## Platform Boundary

Platform-facing contracts are exposed through `ForgeLine.Platform.Windows`:

- `IPlatform` owns the platform clock, window creation, message pumping, and bounded message waiting.
- `IWindow` exposes client dimensions, DPI, focus/minimize state, supported window mode changes, queued window events, and a platform-facing native-handle adapter.
- `NativeWindowHandle` carries the opaque native target required by the future graphics boundary without exposing Win32 types or constants to higher layers.
- `IClock` lives in `ForgeLine.Core` because timing is low-level infrastructure. The Windows implementation uses the runtime high-resolution monotonic stopwatch source.

Direct Win32 interop remains internal to `ForgeLine.Platform.Windows`.

Simulation, game rules, and headless execution do not depend on the Windows platform or client host.

## Startup Flow

The current startup sequence is:

```text
ForgeLine.Client
    ↓
WindowsPlatform / primary window
    ↓
Direct3D 12 device + frontend renderer
    ↓
Boot/loading → Main Menu
    ↓
New Game / Continue / Load Game
    ↓
ClientSessionRequest
    ↓
Dedicated CPU session loader: fresh runtime or validated save restore
    ↓
Presentation extraction + RTS input/camera
    ↓
Gameplay message/render loop
```

The client creates one primary `FORGELINE` window with a 1600×900 requested client area. Direct3D 12 initialization consumes the existing opaque native-handle boundary immediately after window creation and runs on the frontend render owner while the platform continues pumping events. A built-in branded bootstrap appears independently of the runtime manifest. Runtime catalog validation and save discovery run as two cancellable CPU/I/O jobs. The main menu waits for both products and intro completion/skip; indeterminate loading remains responsive if work takes longer. The boot/loading surface and main menu run before any gameplay scenario is constructed.

Before the runtime catalog is loaded, a source-checkout launch resolves the repository root and runs the Asset Compiler against `assets/source` into `assets/runtime`. The compiler's incremental cache keeps unchanged assets inexpensive while ensuring texture/material changes are reflected in normal local launches. CI skips this startup compilation because the workflow performs its explicit clean asset-compilation step before client qualification. Published builds do not contain the repository/tooling markers and therefore never invoke the compiler; they resolve the packaged `assets/runtime` directory beside the executable. Runtime-asset lookup is independent from the process working directory, and `FORGELINE_RUNTIME_ASSETS` may be used to select an explicit precompiled catalog.

If no valid runtime manifest can be resolved after this process, startup fails with the candidate roots in its diagnostic. Production terrain/material textures require a valid compiled runtime catalog; the branded bootstrap fallback does not waive those checks. Simulation and headless ownership remain unchanged. New Game creates a fresh scenario only after the player confirms the selected seed. Continue resolves the newest valid save, while Load Game restores the explicitly selected valid save through the existing persistence service. Corrupt and incompatible saves remain visible but cannot become session requests. The resulting gameplay runtime constructs or restores the canonical battlefield, participants, simulation systems, navigation, cargo transport, logistics, intelligence, combat, and match objectives without referencing Windows or presentation types.

After session selection, a dedicated loading worker creates or restores the complete verified runtime while the window continues pumping events and showing phase progress. Escape cancels loading and returns to the menu after the worker and any preparation owners stop. Recoverable load errors return a clear menu message and preserve the source save. Presentation observers bind only after transfer; gameplay input waits for a matching completed snapshot and a successful gameplay presentation. See [Asynchronous session loading](AsynchronousSessionLoading.md).

The client-provided scheduler remains client-owned. The loading worker creates it for new games, and the transferred session bundle disposes the runtime before its host scheduler exactly once. Restore retains the existing reconstruction scheduler policy. A restart leaves the current loop through the existing restart result and creates a fresh runtime on the next application session, so old authoritative routes, inventories, controllers, snapshots, or orders are not reused.

## Message Loop

`WindowsPlatform.PumpEvents()` drains pending Win32 messages without tying platform processing to simulation or rendering.

The graphics client pumps messages once per rendered frame. Raw input events are drained after platform messages and mapped into frame-scoped RTS camera actions. Present pacing controls the active render loop. Minimize state is propagated separately from the last valid non-zero client dimensions so suspended rendering does not depend on a transient `0x0` resize becoming authoritative.

## Window Events

The platform translates relevant native messages into `WindowEvent` snapshots.

Initial window-event coverage includes:

- creation
- close request and closed state
- resize
- minimize and restore
- focus gain and loss
- DPI change
- window-mode change

Each window event carries the last valid non-zero client size, DPI, focus state, minimize state, and window mode. A minimized or otherwise transient zero-sized `WM_SIZE` does not replace the valid client dimensions. During a window-mode transition, intermediate native resize messages are folded into the transition and the platform emits the final valid resize state after the native placement has completed. Keyboard, mouse-button, pointer, wheel, and focus-loss input are exposed separately through `IWindow.TryDequeueInputEvent` so higher layers never inspect Win32 messages directly.

## DPI Behavior

The Windows platform requests per-monitor-v2 DPI awareness before the first native window is created.

Initial client dimensions are converted to the corresponding outer window size with DPI-aware Win32 sizing. On `WM_DPICHANGED`, the platform applies the Windows-recommended bounds, refreshes client dimensions, and emits a DPI-change event.

If process DPI awareness was already established before ForgeLine initializes, Windows may reject a second process-level change with access denied. That condition is treated as an already-configured process rather than an initialization failure.

## Window Modes

The initial supported modes are:

- `Windowed`
- `BorderlessFullscreen`

Borderless fullscreen uses a normal visible `WS_POPUP` desktop window. The platform captures the previous windowed bounds, resolves the monitor associated with the current window, applies the monitor bounds with a frame refresh, and keeps DXGI exclusive fullscreen disabled.

Returning to `Windowed` restores the normal overlapped/resizable style and the saved windowed bounds. Restored bounds are validated against the currently available monitor work area; an off-screen or invalid placement is constrained or safely centered on an available display.

Persisted Borderless startup and runtime mode changes use the same platform transition path. When the Settings screen requests a client restart for a display-mode or gameplay-binding change, the restart reloads the persisted settings before creating the next native window.

Exclusive fullscreen is not implemented.

## Window Mode Qualification

The Windows qualification path reuses the normal client smoke infrastructure rather than maintaining a separate test host. Run:

```powershell
./build/Invoke-WindowModeQualification.ps1 -Configuration Release -RenderStressInstances 1000
```

The script uses an isolated settings root. It first launches from missing settings and verifies validated Windowed defaults. It then edits the settings file created by the real client, persists `borderlessFullscreen = true`, launches the client again, and verifies startup directly into `BorderlessFullscreen`.

Each smoke report records the requested persisted mode, the last valid visible window mode/client size before orderly smoke shutdown, and the render owner's final graphics surface snapshot. Qualification requires a non-zero visible client size, matching graphics dimensions, no suspended/occluded/pending-resize state, a valid back-buffer index, completed resize generations, at least one submitted frame, and at least one successful Present.

Automated Windows coverage includes:

- default Windowed startup from missing settings;
- persisted Borderless startup through the normal settings loader;
- Windowed -> Borderless -> Windowed and repeated mode switching through native Win32/D3D12 integration tests;
- transient zero-size/suspension -> valid-size recovery;
- missing or invalid persisted display dimensions;
- off-screen/restored Windowed placement;
- graphics pending-resize and occlusion state-machine recovery;
- continued command submission and successful Present activity after recovery.

Manual desktop qualification remains required for behavior that depends on real user focus/display interaction:

- Alt+Tab while Borderless;
- actual OS minimize -> restore while Borderless;
- repeated user-driven mode switching through the Settings UI;
- moving/restoring across changed multi-monitor topology and mixed DPI where available.

For manual cases, confirm that the visible client size becomes valid again, the renderer does not remain suspended/occluded/resize-pending, frame submission and Present resume, and no permanent blank/white surface remains.

## Native Graphics Target

The Direct3D 12 layer obtains the native top-level window target through:

```text
IWindow.NativeHandle
```

Higher-level code does not need to reference `HWND`, `WNDPROC`, Win32 styles, or P/Invoke declarations.

## Shutdown Lifecycle

User close requests and programmatic smoke-test shutdown both destroy the native window through the platform layer.

The lifecycle is:

```text
Close request
    ↓
Destroy native window
    ↓
WM_DESTROY
    ↓
Closed event
    ↓
WM_QUIT
    ↓
Client loop exits
    ↓
Window disposal
    ↓
Platform disposal
```

Window and platform operations are thread-affine and must remain on the thread that created them.

## Pre-Alpha Frontend

A normal interactive launch presents a visible boot/loading sequence followed by the FORGELINE main menu before gameplay exists. The frontend exposes Continue when a valid save is available, New Game, Load Game, Settings, Credits, and Exit. New Game currently exposes Central Divide, Directorate, and a configurable deterministic seed. Load Game discovers the existing save format, keeps corrupt or incompatible entries visible but disabled, and maintains a bounded visible save window around the current focus.

The frontend supports keyboard and pointer navigation. Main-menu and detail focus, primary actions, Back, seed/settings adjustment, hover/pressed feedback, and short presentation-only screen-entry transitions all use the custom Direct3D 12 frontend path. The 1920×1080 reference surface is centered and safely scaled for 16:9, 16:10, ultrawide, and smaller windows; rendering and hit testing consume the same resolved safe-area layout.

After a session begins, Escape opens the pause menu, which includes a Controls entry. Space stops time without a menu: the player keeps looking around and [giving orders](SelectionAndCommandInteraction.md#orders-during-a-pause). Space resumes the match from either state. Closing the menu with Escape or Resume returns to the state from before it was opened. The same Controls reference is available from the main menu, and F1 (or F12) opens the in-game controls/onboarding view.

I and O, or the 0.5X/1X/2X/4X buttons under the resource bar, change the [game speed](SimulationRuntime.md#game-speed). Camera and interface motion follow real time and stay the same at every speed.

Setup, explicit player pause, help, and minimized/zero-size window state all use the existing simulation-owner pause control transition. They are combined as pause reasons so restoring the window cannot resume a match that remains explicitly paused or has help open.

Client settings are loaded from the current user's Local Application Data FORGELINE/settings.json path before every native-window application session. Missing settings create validated defaults; malformed or invalid settings are quarantined and recovered. Schema 3 migrates schema 1/2, preserving camera/display values, gameplay overrides and existing graphics choices. Invalid gameplay or graphics groups recover independently without resetting valid camera/display settings. A changed candidate reloads persisted preferences at the frontend/session boundary. The current settings contract includes window size/mode, UI scale, onboarding visibility, edge scroll, camera pan speed, camera keys, drag-pan binding, gameplay shortcuts and typed graphics presets/overrides. GAMEPLAY ACTION and GAMEPLAY KEY are keyboard/pointer settings rows; conflicting candidates disable APPLY and show a reason. See [supported actions and qualification](GameplayInputAccessibilityAndQualification.md).

Display changes are unsaved 15-second trials using `IWindow.ConfigureDisplay` on the window owner. Keep requires a successful Present at the requested dimensions; the render owner queues and applies the existing synchronized resize. Cancellation/expiry restores previous live size/mode and failed restore attempts a windowed configuration. No trial candidate is saved before confirmation. Graphics construction changes apply at the next session or match, with independent simulation authority. See [graphics settings and display confirmation](GraphicsQualitySettings.md).

See [Pre-Alpha UX and Operations](PreAlphaUxAndOperations.md) and [Pre-Alpha Verification Checklist](PreAlphaVerificationChecklist.md).

## Launch

From the repository root:

```powershell
dotnet run --project src/ForgeLine.Client/ForgeLine.Client.csproj --configuration Release
```

The executable is a Windows x64 host with the D3D12 graphics foundation, RTS camera/input stack, and representative chunked terrain active. The initial strategic camera view spans multiple chunks; pan, rotation, pitch, zoom, edge scrolling, negative/positive chunk traversal, resize behavior, depth testing, and frustum culling can be validated directly against the visible world.

The following gameplay keys are defaults; command cards and help show the active registry mapping. Camera controls retain their existing independent bindings. Default controls are W/A/S/D or Arrow Keys to pan, Q/E to rotate, R/F to change pitch, Middle Mouse drag to pan, and Mouse Wheel to zoom. Left click/drag selects owned units, logistics entities, and buildings; right click issues movement orders for movable selections. Shift + F1 toggles the development performance metrics, which start hidden and render above the normal RTS HUD; F2 toggles world debug visualization, and F3 cycles the development formation selection through Compact, Line, Column, and Wedge. F4–F8 enter placement mode for Command Core, Power Plant, Mine / Extractor, Storage Depot, and Smelter respectively. F9 rotates the selected building clockwise, F10 cycles the strategic overlay, F11 toggles the minimap, and F1 (or F12) opens/closes help. Left click submits a valid placement, and Escape exits placement mode or opens/navigates the pause shell according to the active interaction state. The placement controller only emits a build request; simulation revalidates placement and construction resources when the command executes. After an authoritative victory, defeat, or draw, normal match ticks stop; R restarts with a fresh simulation session and Escape ends the completed session. Edge scrolling is enabled by default. See [RTS Camera and Input](CameraAndInput.md) for camera interaction and coordinate conventions, [Selection and Command Interaction](SelectionAndCommandInteraction.md) for selection/order flow, [Formation Movement and Group Orders](FormationMovementAndGroupOrders.md) for shared group movement, [Building Placement and Construction](BuildingPlacementAndConstruction.md) for the construction lifecycle and controls, and [World and Terrain](WorldAndTerrain.md) for world/chunk semantics, culling, and terrain diagnostics.

## Match HUD

The player-facing HUD is rendered through the existing lightweight overlay path but is independent from the Shift + F1 development metrics toggle.

Detailed statistics remain on Shift+F1 and F2 remains world diagnostics.
The shared version 4 layout publishes the right resource strip, notifications
immediately below it, minimap and left guidance/group/Operations column. It has
no rectangular command dock or selection inspector. Selection release opens
single/group action rings; B/P/U/L/Y/K/H retain their defaults and can be rebound.
Global actions without selection use the same shortcuts. The existing tooltip
beside an open ring displays copied selection/group status and command results.
See [current parity and qualification](HudSurfaceConsolidation.md).

The HUD explicitly waits for a snapshot or player data before rendering authoritative resources. Screen-space panels and glyphs disable face culling and depth testing; the world renders first, followed by gameplay HUD, optional development diagnostics and modal frontend. Empty selection keeps its existing guidance, and contextual actions remain backed by the copied gameplay read models.

It displays the current match state, elapsed time, core resource stock, local power generation/demand, local intelligence counts, owned selection details, Health/Fuel/Ammunition/readiness, building power/inventory information, construction or production progress, and current block reasons.

Alerts are derived from authoritative state for constrained power, blocked production, critical supply, and Command Core damage/destruction. Enemy information is not obtained through raw UI-side entity inspection; intelligence summaries remain scoped to the local faction's intelligence store.

See [Match Flow and Player Experience](MatchFlowAndPlayerExperience.md) for lifecycle, restart, HUD/read-model, and intelligence-filtering boundaries.

## Bounded Smoke Validation

Run:

```powershell
dotnet run --project src/ForgeLine.Client/ForgeLine.Client.csproj --configuration Release -- --smoke-test

# Optional bounded instance stress scene
dotnet run --project src/ForgeLine.Client/ForgeLine.Client.csproj --configuration Release -- --smoke-test --render-stress 1000
```

Smoke mode:

1. initializes the Windows platform;
2. creates exactly one primary native window;
3. initializes the D3D12 device and swap chain, using WARP only when no suitable hardware adapter is available;
4. generates the deterministic development terrain and persistent per-chunk geometry;
5. compiles terrain shaders through DXC, creates the terrain pipeline and depth target, frustum-culls chunks, and submits indexed terrain draws for a short bounded interval;
6. advances the configured skirmish, removes the opposing Command Core through authoritative entity state, advances simulation until the objective system resolves a local victory, and renders the terminal player HUD;
7. reports platform, graphics, world, camera, terrain submission, and completed match state through the normal validation path;
8. requests normal window destruction;
9. waits for graphics work to retire and exits only after orderly graphics/platform cleanup.

CI executes this validation only on Windows runners.

For manual validation, also resize the window, minimize and restore it, move it between displays with different DPI scaling where available, change focus, close it using the system close button, and repeat several debug launches while watching process and USER/GDI handle counts.

See [Presentation Extraction and Debugging](PresentationExtractionAndDebugging.md) for the simulation-to-render ownership boundary, interpolation, debug controls, metrics, and render stress workflow.

## Clean Playable Match Composition

A normal client launch contains the configured Central Divide skirmish only. The earlier standalone Blue-vs-Red tactical fixture and its extra weapons, providers, and units are no longer injected into the playable match.

Combat, sensing, artillery, Fuel/Ammunition, resupply, readiness, opponent behavior, and Command Core victory are exercised by the actual Directorate/skirmish systems. F2 continues to expose their diagnostics without adding presentation-owned gameplay state.

Synthetic generic entities remain available exclusively through `--render-stress <count>` for bounded rendering validation. CI uses that option for graphics stress independently of the headless full-match correctness gate.

## Execution owners

The active client session uses three explicit owners:

- **Platform:** the creating thread of `WindowsPlatform` and `IWindow`; Win32 pumping, input/window-event draining, mutable window state, camera/input controllers.
- **Simulation:** the dedicated `ForgeLine Simulation` thread; all fixed-tick advancement, command-gateway invocation, authoritative ECS/game mutation after startup, pause/terminal control.
- **Rendering:** the dedicated `ForgeLine Render` thread; graphics device/swap chain, renderer resources, resize, draw submission, present, GPU idle and disposal.

The platform copies HWND/initial dimensions into `GraphicsWindowTarget` before starting the graphics owner. The render owner never calls `IWindow` or Win32 APIs. Window size/minimize changes cross as copied frame state.

Gameplay submissions use a bounded client→simulation queue. When full, admission fails instead of blocking the Win32 pump or allocating unbounded history. The simulation owner assigns the normal gateway correlation/target tick/command sequence. Completed command results continue through the separate bounded result queue.

Minimize explicitly requests simulation pause and independently suspends zero-sized rendering. Restore requests resume. This replaces the earlier accidental behavior where a minimized render-loop branch simply skipped simulation advancement.

A terminal completed-tick snapshot freezes normal simulation ticks while event pumping and terminal rendering continue. Escape applies a non-ticking simulation-owned `EndMatchCommand` control transition. Restart shuts down the old render/simulation owners and constructs a fresh session.

See [Client Execution Ownership](adr/ClientExecutionOwnership.md).

### Selected combat-group ring

Group tools provide existing type filters, damaged/unsupplied focus, formation
and group focus. Aggregate counts, composition and covered means are read-only
in the ring tooltip. Ctrl+digits and recall preserve saved assignments. Focus
moves the camera only. Modal, focus, display, session and membership transitions
cancel pending ring gestures.

## Optional operations surface

The operations panel shares HUD safe-area/DPI bounds and retained upload resources. It occupies the shared left column; minimap and free world regions remain available. The tab reserves the guidance bottom band. Client render frames carry immutable operations interaction state; completed-tick snapshots carry copied facility and route facts. Help/pause frames that skip normal gameplay explicitly cancel retained dashboard clicks. No second UI framework or simulation write path is introduced. See [operations controls and qualification](ProductionAndLogisticsOperations.md).

## Alert and strategic-layer controls

FOCUS alert rows center/select their revalidated local target; OPS explains unavailable navigation and opens the relevant operations filter. Existing minimap layer buttons, F10 cycling, F11 visibility and targeting/drag controls remain. Full layer names, explicit N/A - UPDATING, and shape keys distinguish unavailable data from captured states; brownout adds a diamond. See [authority and qualification](ActionableAlertsAndStrategicMap.md).

## Adaptive frontend geometry

Frontend menus, setup/load/settings, loading, controls and pause use the same immutable
`FrontendGeometry` value for drawing and hit testing. The platform owner resolves physical
client-pixel bounds using actual window DPI and current UI scale, then publishes that value
with the surface. The render thread never reads mutable window state. A stale surface after
resize waits for matching geometry; zero-size/minimized surfaces suspend rendering.

Up/Down and the mouse wheel scroll long controls/credits pages, and navigate the existing
settings/save lists. Focus remains visible as row capacity changes. Enter, Escape, Back and
existing actions retain their meanings. Stationary mouse position does not override keyboard
navigation. Disabled/absent commands and static setup labels never activate adjustments.
Resize, DPI/scale changes, focus loss and modal ownership changes suppress held input until
release, clear hover/pressed state and preserve model focus. Closing help/pause still consumes
the gesture before gameplay resumes. `GameplayHudLayout` retains separate ownership.

See [named regions and migration](FrontendLayout.md) and [qualification](FrontendLayoutQualification.md).

## Static cinematic menu presentation

After the first interactive menu frame, the render owner starts one bounded CPU read of
`branding.forgeline.menu.directorate` from the already validated runtime catalog. GPU texture
creation runs outside command recording on that same render owner, with deferred upload
waits. The image is clipped to named visual-only regions; enabled commands and hit targets
are unchanged. Low/software quality uses a smaller mip chain. Gameplay pause never replaces
the current battlefield with title art. Entering a match disposes the frontend image; return
creates a fresh frontend owner. See [policy and qualification](CinematicFrontend.md).

## Nonmodal gameplay menus

[Input ownership and qualification](GameplayInputAccessibilityAndQualification.md) defines ring/Operations coordination before world input and reuse of the original press sequence.

Only actual published controls own menu input; centers and gaps retain their documented routing. See [input ownership](GameplayInputAccessibilityAndQualification.md) for the exact surface rules.

Menu gestures and release identity follow the [shared input ownership contract](GameplayInputAccessibilityAndQualification.md), including cancellation outside the original action.

Transient menus use the bounded coordinator and actual visible input regions. See [input ownership and qualification](GameplayInputAccessibilityAndQualification.md) for registration, dismissal and event-ownership rules.

[Executed interaction qualification](NonModalHudQualification.md) records the
source identity, sequence tests and remaining native/human acceptance.

## Minimap display lifecycle

The platform owner computes minimap hover motion using monotonic elapsed UI time, actual pointer location, DPI and UI scale. Each `ClientRenderFrame` carries the resolved physical-pixel rectangle to the render owner; drawing and pointer capture do not use competing scales. Focus/minimize/pause suppression, session change, display-resize or DPI/scale transition and motion-clock interruption clear stale animated state. Reduced-motion and Low quality settle immediately. The target remains within the HUD safe area and accounts for notifications, the top resource strip, lower-left secondary view and any published radial action ring. Native 720p/4K/ultrawide and mixed-DPI visual approval remains a separate qualification step rather than a property proven by geometry unit tests.

## Context-specific gameplay shortcuts

The game uses saved gameplay bindings for category invocation. Unselected B/P/U/L/Y/K/H open the corresponding ring at a valid live pointer, not at an inferred unit or automatically chosen screen center. Q/E rotate a current building preview counterclockwise/clockwise; the existing F9 clockwise binding remains available. An open paginated ring submenu uses Q/E to step between actual pages. Otherwise Q/E continue to rotate the RTS camera with existing saved bindings. The active input owner prevents the same key edge from producing both operations. The disabled/empty category ring explains which building or unit must first be selected.
