# RTS Camera and Input

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

<details>
<summary>On this page</summary>

- [Purpose](#purpose)
- [Coordinate Convention](#coordinate-convention)
- [Default Controls](#default-controls)
- [Raw Input](#raw-input)
- [Input State and Action Mapping](#input-state-and-action-mapping)
- [Minimap camera and command input](#minimap-camera-and-command-input)
- [HUD input precedence](#hud-input-precedence)
- [Camera State](#camera-state)
- [Whole-map overview](#whole-map-overview)
- [Edge Scrolling](#edge-scrolling)
- [Projection and Picking APIs](#projection-and-picking-apis)
- [Diagnostics](#diagnostics)
- [Terrain Validation Scene](#terrain-validation-scene)
- [Navigation Regression Coverage](#navigation-regression-coverage)
- [Adaptive frontend geometry](#adaptive-frontend-geometry)
- [Gameplay usability](#gameplay-usability)
- [Native tactical pointer and map footprint](#native-tactical-pointer-and-map-footprint)
- [Nonmodal gameplay menus](#nonmodal-gameplay-menus)
- [Minimap hover expansion (current implementation)](#minimap-hover-expansion-current-implementation)
- [Contextual Q/E rotation and radial paging](#contextual-qe-rotation-and-radial-paging)

</details>

## Purpose

The RTS camera/input foundation separates native device events, semantic action mapping, presentation camera behavior, and simulation command generation.

The implemented boundary is:

```text
Win32 messages
    ↓
ForgeLine.Platform.Windows raw input events
    ↓
ForgeLine.Input state + RTS action mapping
    ↓
ForgeLine.Presentation camera / selection interaction
    ↓
view/projection data + presentation movement requests
    ↓
ForgeLine.Client
    ↓
simulation commands
```

The camera never writes simulation state. Selection consumes camera rays and extracted render instances; gameplay changes still cross the fixed-tick command boundary.

## Coordinate Convention

The camera foundation establishes the initial FORGELINE presentation convention:

- world up is **+Y**
- the primary ground plane is **X/Z**
- yaw zero looks horizontally toward **+Z**
- positive yaw rotates the camera view toward **+X**
- camera pitch remains negative so the camera looks downward toward its target
- view/projection math uses the .NET/System.Numerics right-handed camera convention
- projected depth uses the Direct3D-compatible normalized range **0..1**, with one at the near plane and zero far away
- screen coordinates use a top-left origin with +X right and +Y down
- ground-right is `Cross(GroundForward, worldUp)`, matching the active right-handed view; at yaw zero screen-right is world **-X**
- A/Left and the left edge move the view left; D/Right and the right edge move it right, including after camera rotation
- dragging moves the ground with the pointer; wheel-up zooms in and wheel-down zooms out around the pointer, within configured limits

The camera target/focus point lies on arbitrary world coordinates. The Windows client initializes its target at the sampled development-terrain height near the world origin; panning then remains a presentation transform that follows the terrain and can cross chunk boundaries without mutating world state.

## Default Controls

The gameplay client uses the perspective reference from `RtsVisualReference`:
45 degrees yaw from +Z toward +X, -55 degrees engine pitch (55 degrees downward
from the horizontal), 45 degrees vertical field of view, and zero roll.
Camera-to-target distances are 120 m for close tactical, 420 m for normal gameplay,
and 1,000 m for strategic review. New matches start at the 120 m close tactical bookmark. Interactive zoom starts at 20 m and ends where the complete map is on screen; see [Whole-map overview](#whole-map-overview).
`--reference-zoom CloseTactical|NormalGameplay|Strategic|Overview|Sweep` selects a launch bookmark
without persisting a user preference. `Overview` starts with the complete map on screen, so that the overview can be
measured like the other bookmarks with `--visual-qualification-output`. `Sweep` starts at 20 m and turns the wheel by itself, out to the complete map and back in about five seconds each way, until the client closes. Authoring uses 2560 x 1440 at 100% render/UI
scale; compatibility review includes 1920 x 1080, 3840 x 2160, and 3440 x 1440.
The reusable `RtsCameraSettings` defaults remain available to isolated tools;
the game client explicitly uses the reference configuration.

Unit, completed-building, prop and resource rendering selects existing mesh LODs
from the projected bounding-sphere diameter in 1440-height reference pixels.
This incorporates object scale, view depth and field of view while preserving
relative screen coverage across display resolutions. Thresholds are 90/28 pixels
for units, 150/45 for buildings, and 65 pixels for the world's reduced mesh.
A 12% hysteresis band retains the previous visible object's LOD. Entity generation
and stable presentation identity prevent a recycled entity inheriting another
object's state; invisible/removed objects leave history after the next frame.
Construction/destruction representations and collision remain independent.
Missing unit/building reduced meshes retain the base mesh when available.

These thresholds require visual qualification before production acceptance.

`Home` focuses the current owned, live Command Core using the completed-tick display snapshot. If no core survives, the lowest stable owned completed-building identity is the fallback; with no eligible building it does nothing. Focus preserves yaw, zoom and selection, returns a manually changed pitch to the pitch of the current zoom, and never submits a gameplay command. Base focus is configurable through the gameplay registry. A custom camera binding using Home takes precedence over the default gameplay shortcut; help shows CAMERA KEY until base focus is rebound.

Control groups retain Ctrl+digit assignment, digit recall and Ctrl+Shift+digit clearing. While the [unit menu](UnitMenu.md#ordering) of a factory is open, the digits order units instead. Two separate unmodified presses of the same assigned digit within 350 ms recall and then focus the current visible owned surviving members' mean position. The interval is constructor-configurable for tests. Holds, modifiers, another slot, empty groups, session replacement, help/pause and display/focus transitions break the sequence. Short key presses completed between frames are retained once; operating-system repeats are ignored.

Each successful saved-group recall opens exactly one [shared action ring](GroupActionMenus.md), even if the same members were already selected. Current selection, saved slots and simulation-owned movement groups stay separate. Lost generations/authority are pruned independently of camera visibility; a partly visible group keeps full command membership and uses a marked visible anchor. Outside right-click closes the ring and submits the existing whole-selection move once.

Focus cancels held world/minimap gestures and shows a brief nonblocking camera message. Viewport, DPI and UI-scale changes suppress held input until release and cancel placement, targeting and double-click/double-tap state. Native interactive monitor transitions remain manual qualification.

| Action | Default |
| --- | --- |
| Pan forward | W or Up Arrow |
| Pan backward | S or Down Arrow |
| Pan left | A or Left Arrow |
| Pan right | D or Right Arrow |
| [Follow the selection](#following-units) | J |
| Rotate left | Q |
| Rotate right | E |
| Pitch up / shallower | R |
| Pitch down / steeper | F |
| Drag pan | Middle Mouse Button |
| Zoom | Mouse Wheel |
| Edge scroll | Enabled by default |
| Single selection | Left Mouse Button |
| Add/remove selection | Shift + Left Mouse Button |
| Box selection | Left-drag |
| Toggle box selection | Shift + Left-drag |
| Movement order | Right Mouse Button, given on release |
| Facing (one unit) or line (group) | Right-drag; left click cancels |
| Reverse | Hold X + Right Mouse Button |
| [Sight and fire preview](CoverAndVisualOcclusion.md#player-operation) | Hold G; with Shift from the pointer |

Camera bindings are represented by `RtsCameraBindings`. Selection conventions use the standard mouse buttons and Shift directly. Gameplay shortcuts use the shared `GameplayBindingRegistry`, with camera-aware conflict validation and cached key captions.

The pre-alpha client persists the existing `RtsCameraBindings` contract in `%LOCALAPPDATA%\\FORGELINE\\settings.json`. Camera pan, rotation, pitch, and drag-pan bindings can therefore be changed without adding a second input model. Settings validation rejects unknown/no-button values and duplicate primary camera actions. Settings also exposes the gameplay actions, including dock navigation and activation. Schema 1 migrates without rewriting camera values; invalid gameplay overrides alone recover while valid camera/display settings survive. See [editing and overlap rules](GameplayInputAccessibilityAndQualification.md).

Escape opens Pause and its Controls page. Unmodified F1 toggles a compact, nonmodal, semi-transparent statistics selector. Public builds expose only bounded FPS and frame-time metrics; Developer builds with an active authorized session also expose independent Rendering, Navigation, World, Logistics, Sensors, Combat and Entities overlays. Switching a category changes only the existing DebugOverlayController selection; it never writes simulation state. Closing the selector with F1, Escape or a click outside preserves selected overlays, and a panel click cannot pass through to orders or selection. The full developer console remains accessible only through Escape → DEVELOPER TOOLS in an activated Developer build. F1 does not open it. F10 opens the [situation map](GraphicalBattlefieldHud.md#situation-map). Shift+F12 toggles the optional match guide; retired Shift+F combinations remain absent. Space stops time and leaves camera, selection and orders usable; see [orders during a pause](SelectionAndCommandInteraction.md#orders-during-a-pause).

## Raw Input

`ForgeLine.Platform.Windows` translates the Win32 messages needed by the RTS interaction layer into `PlatformInputEvent` values.

The public platform boundary exposes:

- key down/up
- mouse-button down/up
- pointer movement in client coordinates
- mouse-wheel delta in client coordinates
- focus-loss notification

The higher-level input project does not inspect Win32 messages or virtual-key constants.

## Input State and Action Mapping

`InputState` maintains held keys/buttons and per-frame pointer/wheel deltas.

`BeginFrame()` clears only transient values. Held state and the last valid pointer position remain available across frames. Native pointer-leave invalidates pointer position and clears mouse gestures, preventing stale edge pan and drag displacement on re-entry. Modal transitions suppress held keys and buttons until their corresponding release, including native key-repeat messages. Focus loss clears both held input and suppression.

A focus-loss event clears:

- held keys
- held mouse buttons
- pointer validity
- pointer delta
- wheel delta

This prevents stuck camera motion and cancels an in-progress selection gesture when the application loses focus.

`RtsCameraActionMapper` converts raw state into an `RtsCameraInputFrame` containing:

- normalized pan axis
- rotation axis
- pitch axis
- zoom steps
- drag-pan state
- pointer position/delta

`RtsSelectionController` independently interprets left/right mouse state plus Shift for selection and movement intent. It owns no simulation state.

## Minimap camera and command input

The production minimap uses the same canonical X/Z world bounds as the minimap model. Pointer coordinates are normalized within the DPI-aware map rectangle and converted back to world X/Z; terrain sampling supplies the presentation target height.

Left click moves the camera to that point and left-drag pans it continuously, both with the configured camera smoothing. This changes only `RtsCamera` presentation state. Right click with a non-empty current selection produces the existing movement-order request instead of mutating movement components directly.

During Attack, Attack Move, Retreat, or Fire Mission targeting, minimap clicks use the existing tactical `PlayerActionRequest` path. Direct Attack accepts only currently `Identified` tactical targets copied into the player action snapshot. Detected contacts remain opaque intelligence contacts and cannot leak hidden entity IDs or live transforms into direct attack behavior. Fire Mission may carry an `IntelligenceContactKey` or a currently visible coordinate and is revalidated by simulation.

The minimap captures its pointer gesture through `HudInteractionContext`, so the same click cannot also become world selection, placement, or a second movement/targeting gesture.

## HUD input precedence

`HudInteractionContext` is the reusable frame-scoped boundary between player-facing HUD interaction and world interaction. The client begins a fresh HUD interaction frame for the active simulation session, accumulates pointer/keyboard capture from the action and targeting surfaces, and evaluates that result before camera input, building placement, selection, movement, or other world gestures.

The action panel uses the same `GameplayHudLayout` action-dock region for rendering origin and hit testing, so DPI/UI scaling cannot cause the visual panel and its pointer-capture bounds to drift apart. A new simulation session clears transient capture state before the new session can drive world interaction.

Modal help and pause capture input before all HUD and world handling. Both their opening and closing frames consume input; selection gestures, placement, minimap drags, targeting and pending presentation requests are cancelled without clearing the current selection. Help uses the existing frontend controls renderer, with a complete bounded text stream and the complete current control rows above the Back button. Controls fit within the physical viewport even when UI scale is raised; rendering and Back hit testing share that scale. Growth reuses buffers after the first required increase, up to 131,072 vertices (3 MiB per frontend frame buffer).

HUD pointer capture masks camera wheel, drag and edge input at the action-mapping boundary while preserving keyboard camera navigation when keyboard focus is free. Unfocused windows cannot dispatch gameplay input.

HUD capture is presentation state only. It decides which input surface receives a gesture; it never authorizes or applies gameplay state changes. Player-authored changes continue through the existing request/command boundary.

## Camera State

`RtsCamera` owns only presentation state:

- target/focus point
- yaw
- pitch
- distance/zoom
- derived position

These public values are the *displayed* camera. Rendering, picking, box selection, placement and the minimap footprint all read them, so interaction always matches the visible frame. Input changes a separate internal goal, and the displayed camera eases toward that goal.

Movement uses elapsed frame time and therefore does not depend on render FPS. Zoom and drag-pan use event deltas directly because their input already represents discrete or per-frame displacement.

`RtsCameraSettings.SmoothingTimeSeconds` is the time constant of the exponential easing; the game client uses 0.08 seconds (`RtsVisualReference.GameplaySmoothingTimeSeconds`). Easing integrates the goal's motion within each frame. A steady pan therefore follows the same path at every frame rate, and a mixed pan, rotation, pitch and zoom sequence ends within 0.5 m, 0.001 rad and 0.01 m of distance at 30, 60 and 144 Hz. A smoothing time of zero applies every change at once and is the default for isolated tools. Drag-pan is never delayed. `ApplyState` and `CenterOn` take effect immediately and drop pending motion.

With `ZoomToPointerEnabled`, zooming in and out keeps the ground point under the pointer in place, measured on the horizontal plane through the camera target. Target and distance ease with the same factor, so the point also stays fixed during the motion. On terrain above or below the target height the point can drift. Near or above the horizon the pull is limited to four times the change in camera distance. Without a valid pointer, zoom uses the screen centre.

`GlideTo` eases to a focus destination and settles within about one second. Home, control-group focus, alerts, Operations and the minimap use it. Any pan, drag, rotation, pitch or zoom input ends the glide at the displayed position.

See also [Following units](#following-units).

The game client attaches the session terrain with `RtsCamera.AttachTerrain`, which adds three rules to every update:

- The target follows the ground below it. The height eases with the same smoothing as the rest of the camera, also while dragging.
- The camera stays at least 4 m above the ground at its own position (`MinimumTerrainClearance`). Where higher ground lies behind the target, the whole view rises; yaw, pitch and distance do not change. `GroundHeight` returns the target height without this lift, and pointer-to-ground picking uses it.
- The target stays on the map. At the minimum distance it may pass the edge by 16 m (`MapEdgeMargin`); this margin shrinks to zero at the maximum distance. In the second half of the zoom range the target also moves toward the map centre (see [Whole-map overview](#whole-map-overview)). Pan, edge scroll, drag, zoom, minimap and focus jumps share this limit.

The camera only reads `ITerrainQuery`. `ApplyState` keeps the given state exactly until the next update. Cameras without attached terrain, such as the render-thread copy and reference captures, neither follow the ground nor have bounds. Buildings, trees and units do not affect the camera.

General settings expose `ZOOM TO CURSOR` and `SMOOTH CAMERA`; both are on by default and apply immediately. Reduced UI motion also turns smoothing off. Opening a modal surface pauses camera motion until gameplay resumes.

Pan speed scales with camera distance using configurable limits so strategic zoom remains usable without making close zoom excessively fast.

## Interface keys

| Action | Default | Effect |
| :--- | :--- | :--- |
| `AcknowledgeAlerts` | N | Marks all current reports as seen |
| `ReducedInterface` | Z | Only what needs attention, and back |
| `HideInterface` | V | Hides all panels and map symbols, and back |

See [command station](GraphicalBattlefieldHud.md#command-station). While a building is being placed, the full interface is always on.

## Following units

J keeps the camera on the selected units (`FollowSelection`, rebindable in the controls settings; a saved binding that already uses J keeps it). A hint shows for three seconds what is followed and how to stop, for example `FOLLOWING 4 X SCOUT VEHICLE / J OR PAN STOPS`.

- **Who is followed**: the own units that were selected when the key was pressed. Later selections and orders do not change it. Buildings and enemy contacts are never followed.
- **What stays free**: zoom, rotation and pitch. Zoom to cursor zooms around the followed units meanwhile.
- **What ends it**: J again, panning, edge scroll, drag, every jump (Home, control group, alert, Operations, minimap), the end of the match and the loss of the last unit. The camera then stays where it is.
- **Losing members**: the centre moves to the remaining units over about one second (`MemberLossSmoothingSeconds`) instead of jumping.
- **Smoothness**: `RtsCameraFollowController` averages the same positions between two ticks that the renderer shows, at every game speed. `RtsCamera.Follow` hands this moving centre to the normal camera easing, so 20 ticks per second do not show as steps. The camera stays behind moving units by its smoothing time, less than 3 m at 12 m/s.
- **Limits**: the map edge and the centring of the [whole-map overview](#whole-map-overview) still apply. At the maximum distance the view therefore does not move.

Following reads only the displayed snapshot. It sends no command, and a new session never takes over followed units.

## Whole-map overview

`RtsCameraSettings.WithOverviewOf(map)` extends the zoom until the complete map is on screen, at every yaw and on every landscape display. The maximum distance follows from the map size: about 4,000 m for a 2,048 m map and 8,000 m for a 4,096 m map. The game client uses it for every session. Isolated tools and reference captures do not, and distances from 120 m to 1,000 m look the same with and without it.

- **Pitch** follows the zoom: -40 degrees at 20 m, -55 degrees from 120 m to 1,000 m, and -80 degrees at the maximum distance. R/F adds an offset that stays while zooming; Home removes it (`ResetPitch`).
- **Wheel steps** scale the distance by 0.88 up to 1,000 m and by 0.80 above. The whole range takes about 40 steps, and equal steps out and in return to the same distance.
- **Pan, edge-scroll and drag speed** grow with the distance above 1,000 m, so crossing the screen takes the same time.
- **Target**: from half the maximum distance on, the allowed area shrinks toward the map centre. At the maximum distance the view is always centred, so panning, Home and minimap clicks do not move it there.
- **Depth**: the near plane moves out by 0.05 m per metre of camera distance, and by 0.1 m per metre above 1,000 m. The far plane lies at 40,000 m and moves out only where the map needs it. Depth [runs backwards](adr/ReversedDepth.md), so a road stays apart from the ground 3 cm below it at every distance. Reference pictures use the same share, so they show no flicker that a match does not have.
- **Terrain**: coarse ground of the whole map is always in graphics memory, so zooming out never waits for terrain. Maps of up to 16 x 16 chunks also keep all fine chunks.
- **Detail that is too small to read** fades out. Vegetation and scattered rocks leave one after another as they become tiny on the screen; forests stay visible as a whole, see [Forests](Graphics.md#forests). Where the processor draws them, they shrink away from 1,200 m to 3,000 m instead. Shadows fade from 1,200 m to 2,400 m. Haze keeps the strength it has at 1,200 m.

With zoom to cursor, the pointed ground is exact at the end of each zoom motion. While the pitch changes as well, it can drift slightly during the motion.

### Frame time in the overview

Measured with version 0.1.574 on Central Divide at 1920×1080, Medium, on an NVIDIA RTX PRO 5000 Blackwell Laptop (driver 32.0.15.9653). Three alternating runs of 500 frames each; every value is the median of the three runs, in milliseconds.

| View | Frame p50 / p95 / p99 | CPU work p50 / p95 | GPU p50 / p95 |
| --- | --- | --- | --- |
| Strategic, 1,000 m | 16.67 / 16.84 / 22.38 | 2.27 / 3.59 | 1.35 / 1.62 |
| Overview, complete map | 16.67 / 16.83 / 22.43 | 3.01 / 4.62 | 1.13 / 1.37 |

The display limit of 60 Hz sets the frame time in both views. The overview needs about 0.7 ms more CPU time and 0.2 ms less GPU time. About one frame in a hundred takes 22 ms in both views; the cause is not known.

Zooming through the whole range was measured with version 0.1.579 in a live match (`--reference-zoom Sweep`, 1,800 frames in 31 seconds, same machine and settings):

| Map | Frame p50 / p95 / p99 | GPU p50 / p95 / max | Frames above 33 ms after the first 4 s |
| --- | --- | --- | --- |
| Central Divide | 16.67 / 18.54 / 33.55 | 0.83 / 1.04 / 1.45 | 1 (36 ms, waiting for the display) |
| Split Basin | 16.67 / 21.87 / 36.50 | 1.13 / 1.24 / 4.49 | 0 |

In the first four seconds of a match single frames took up to 234 ms in these runs, with and without zooming. The .NET runtime was still running the quick first version of the code, because it waits for a quiet moment before it optimizes. The client now lets it optimize at once (`CallCountingDelayMs` in `ForgeLine.Client.csproj`).

The same live match before and after that change, same machine, one run each, frames after the 64 warmup frames:

| Run | Longest frame | Frames above 33 ms | Frame p99 |
| --- | --- | --- | --- |
| Central Divide, sweep, 1,200 frames | 234 → 36 ms | 18 → 1 | 38.6 → 22.6 ms |
| Split Basin, sweep, 1,200 frames | 88 → 60 ms | 26 → 5 | 39.2 → 23.0 ms |
| Split Basin, start in the overview, 512 frames | 82 → 34 ms | 22 → 1 | 54.6 → 22.6 ms |

One frame during the warmup right at the start took 0.4 to 0.7 seconds in these runs. The runtime translated the code of the whole renderer in it. The published game now brings its code precompiled and draws its first frames behind the loading screen, see [smooth match start](adr/SmoothMatchStart.md).

### Unit symbols

With [military map symbols](MilitaryInterface.md#map-symbols), the default, every unit in sight carries a symbol of 24 px. The frame shows the side, so own vehicles have one too. Enemies carry it from the closest view, own units from 90 m to 160 m on. Units of one side that would cover each other share one symbol: it names the most frequent type, a number and marks above it give the size, and a bar below shows the lowest strength of the own members. [Example with 200 units](evidence/map-symbols/battle.png), above the pictures, below the symbols.

### Infantry markers

The setting **Map symbols: Pictures** shows simple markers instead.

Both sides drive the same vehicles, so **every enemy unit in sight carries a marker** (16 px) with its role icon and a full frame in the enemy color, from the closest view up to the overview. An own vehicle has none. [Example](evidence/unit-contrast/clear-day.jpg), close and at normal distance.

A soldier is only a few pixels high at normal playing distance. Rifle squads and combat engineers on the own side therefore carry the same marker with an underline instead of a frame. It fades in between 90 m and 160 m, stays through the tactical range and gives way to the overview symbols between 1,000 m and 1,300 m.

In both settings the following rules apply. Own squads with pictures have an underline and enemy squads a full frame, in the colors of the chosen team palette; selected squads use the selection color. Squads that stand on the same spot of the screen share one marker. An enemy that would share one with its neighbor keeps a small red dot of its own, so that it never looks like an own vehicle. At most 256 markers are drawn, and enemies appear only while they are identified and in sight. The Unit Highlights setting applies: "Selected only" marks selected squads and "Off" none.

### Overview symbols

Between 1,000 m and 1,300 m, symbols fade in for units, convoys, buildings and enemy contacts, and the terrain loses most of its color. Unit models fade into their symbols from 1,300 m to 1,800 m; building models stay. Symbols take over pointer input at the middle of the fade, 1,150 m. Views without the whole-map overview have no symbols.

- **Groups** are the cells of a fixed world grid. The cell size doubles with the distance, so that symbols (28 px) are at least about 44 px apart. Panning and rotating therefore never regroup, and zooming in only splits groups. Units, convoys, buildings, units in the air and each enemy kind have separate groups; their symbols move apart where they would overlap.
- **Limit**: at most 512 symbols. A map that would need more gets larger cells, so nothing is left out.
- **Content**: the sign of the most frequent type (a command building always wins), the number of members, and for own units the lowest strength and the worst supply state. Below 2,600 m, own groups also show the lowest readiness as a thin white line, low ammunition, and the order if all members share it. The name of the symbol under the pointer appears below it. With the setting Pictures, own symbols have an underline and enemy symbols a full frame, so the side does not depend on color there either. A small roof above the symbol marks [what flies](AirMovement.md#on-the-screen), here and on the markers of the tactical view.
- **Enemies** follow the minimap rules. Hidden enemies have no symbol, and an enemy construction site appears only while its ground is in sight. Identified ones show type and count, without health. A detected contact has the frame for unknown at the reported position. A lost contact has a broken, hollow frame with its age; it keeps the type only if the last report identified it. [Examples](evidence/map-symbols/overview.png).
- **Selection**: a click selects exactly the living own members of the symbol, and a box selects the members of every symbol whose centre is inside. Shift completes a partly selected group and removes a fully selected one. Double-click has no extra effect.
- **Orders** work as usual for the selected units. An attack on an enemy symbol targets the nearest member that the selected units can attack; an anonymous contact only accepts a fire mission.

## Edge Scrolling

Edge scrolling is optional and configured through `RtsCameraSettings`.

It activates only when:

- edge scrolling is enabled
- a valid pointer position exists
- the pointer is inside the client viewport
- the pointer enters the configured activation zone

Losing focus invalidates the pointer for edge scrolling until a new pointer event arrives.

## Projection and Picking APIs

`RtsCamera.GetMatrices(width, height)` returns:

- view
- projection
- combined view-projection

`ScreenPointToWorldRay` produces the world-space ray used for entity picking.

`TryScreenPointToWorldOnHorizontalPlane` intersects that ray with a configurable horizontal world plane. Movement-target resolution then samples the current terrain height at the resolved X/Z position before the request is handed to the client command boundary.

`WorldToScreen` projects a world point into client pixels and reports normalized depth plus current clip visibility. Drag-box selection uses this projection and only includes visible entities whose projected centers are inside the screen-space rectangle.

These helpers do not read live simulation state. Entity picking uses immutable/interpolated `RenderWorld` instances extracted from simulation snapshots.

## Diagnostics

`RtsCamera.GetDiagnostics()` exposes:

- camera position
- target
- yaw
- pitch
- distance
- pointer position and validity

The Windows client emits camera diagnostics at startup, periodically while running, and at shutdown.

Interaction diagnostics additionally expose selected count, hovered entity, last movement-command sequence, accepted/rejected target counts, and command execution tick.

## Terrain Validation Scene

The current client renders the representative chunked heightfield world through the RTS camera and populates visible test entities with local/foreign ownership plus selectable categories.

The scene directly exercises:

- keyboard and drag panning across chunk boundaries
- edge scrolling
- yaw rotation
- pitch
- zoom
- window aspect changes
- chunk-level frustum culling
- world-space depth-tested terrain
- single/toggle/box selection
- ownership/category filtering
- right-click movement-command submission

Terrain remains world/presentation state rather than simulation gameplay state. See [Selection and Command Interaction](SelectionAndCommandInteraction.md) for the interaction/command ownership boundary and [World and Terrain](WorldAndTerrain.md) for the canonical coordinate model and terrain-rendering boundary.

## Navigation Regression Coverage

Camera tests verify view-projected left/right and forward/backward movement after rotation, keyboard/edge equivalence, drag polarity, 60/144 Hz distance, pointer-anchored zoom within two pixels on every frame, 30/60/144 Hz smoothing equivalence, bounded and interruptible focus glides, zoom limits and resized viewport edges. Input tests cover focus loss, pointer leave/re-entry, HUD pointer capture and held-input suppression. Historical client cases cover the former help path; current F1 checkbox-menu and retired-key migration behavior still require manual input review. Selection tests cover modal drag cancellation with selection preserved. Frontend tests verify the complete controls text and footer at 1024x720, 1600x900 and 2560x1440, including raised UI scale and reusable buffer growth.

Terrain tests pan a 20 m camera across the Central Divide ridge at 25 and 55 degrees with the view along, against and across the motion. They also check the map limit for every movement source on both authored maps and on 2,048, 3,072 and 4,096 m generated terrain. Zoom and pitch retain their configured bounds.

The integrated controller journey covers keyboard/drag pan, zoom bounds, unit/building selection, commands, first-press help, focus recovery and display changes. See [Interaction qualification](InteractionQualification.md) for the state matrix, automated limits and manual display checklist.

## Adaptive frontend geometry

Frontend drawing, hit testing, DPI and live-resize behavior share the client-owned geometry contract. See [Windows Client](WindowsClient.md) for the full lifecycle and layout rules.

For frontend scrolling, focus retention and Enter/Escape/Back behavior, see [Windows Client](WindowsClient.md).

See [named regions and migration](FrontendLayout.md) and [qualification](FrontendLayoutQualification.md).

## Gameplay usability

F1 opens or closes the small statistics selector in active gameplay, including
Public builds (FPS/frame-time only). Authorized Developer builds add Rendering,
Navigation, World, Logistics, Sensors, Combat and Entities switches. Escape closes
the selector first; the full developer menu remains under Pause → DEVELOPER TOOLS.
F1 does not activate developer permissions or the developer console. Unmodified
F12 has no help action; the live loop does not handle Shift+F1. F3-F9 and their
old placement/debug combinations remain retired.
Gameplay overrides using them are dropped during settings load; affected camera
slots receive available ordinary default keys without resetting other settings.
F10/F11 remain the player keys for the situation map and the minimap. Windows modifier decoding and
press/release suppression retain their normal ownership.

Enabled action cards activate on the first click. Clicking a building card
starts its placement preview; the next world click places it through the
existing validated command boundary. Enter/Place remains a keyboard alternative,
not a required second confirmation. Disabled/pending cards and page changes
never dispatch commands. The operating-system pointer is the only mouse cursor;
world targeting feedback and minimap markers remain contextual indicators.

HUD text uses a larger 14 px base at unit scale. Onboarding uses 18 px headings,
16 px body text, word wrapping and 23 px line spacing. DPI and UI scale are
resolved once; body text keeps a 14 physical-pixel floor. The guide remains at
the safe top-left corner. Narrow/short regions show the objective and binding in
a compact state. Click the hint to slide it away, then click HINT > to restore it.
Shift+F12 also toggles the guide. With the dock/Operations closed and default Tab
available, Tab focuses the hint; Enter/Space toggles it with a visible focus rail.
Existing menu navigation, camera bindings and unfocused Space-to-pause retain
priority. Minimized state lasts only for the current match; new objectives do not
reopen it. Turning onboarding off removes the hint and tab entirely.

## Native tactical pointer and map footprint

Gameplay replaces the Windows pointer with a single authored native cursor through `IWindow.SetCursorImage`; UI/pause/focus/session exit restores Windows ownership. All eleven cursor roles use exact compiled hotspots and prepared 24/32/48/64-pixel DPI/scale variants. Input coordinates and click/drag thresholds are unchanged. The minimap fits current camera ground-plane rays through the existing world-to-map transform; decorative panels and clipped marker pixels introduce no new hit area. [Tactical contracts and limitations](GraphicalTacticalInterface.md) and [qualification](GraphicalTacticalInterfaceQualification.md) include native dimensions, focus restoration, privacy, resize/DPI tests and pending physical-pointer review.

## Nonmodal gameplay menus

`TransientHudMenuController` coordinates the existing dock and Operations before
controller actions and world input. A world-origin press dismisses every transient
menu, then the original retained input reaches the existing selection, move,
placement or targeting owner exactly once. No synthetic event is injected.
Selection and target intent are not menu state. Right click during placement or
targeting cancels that intent and is reserved from movement on the same frame.

Dock tabs, actual cards (including disabled cards), paging and footer controls
own input. Empty card capacity, decorative dock background and gaps do not.
The visible Operations information panel deliberately owns its entire background
so its readable content cannot conceal a world command. Status, minimap, alerts,
selection controls and onboarding retain their independent input owners.

Menu-origin gestures retain ownership through release outside the panel. A brief
press/release outside cancels before UI activation. An action already activated
on pointer-down is not replayed or rolled back on release. Closing is logical and
immediate: animation opacity never adds capture. Escape closes the whole transient
stack before target cancellation or Pause; true modal/settings/display states keep
priority. Focus loss, display/layout, selection identity and session transitions
clear transient ownership and cancel retained gestures. Dock keyboard focus applies
only over its controls, leaving free-world camera input available.

Transient menus use the bounded coordinator and actual visible input regions. See [input ownership and qualification](GameplayInputAccessibilityAndQualification.md) for registration, dismissal and event-ownership rules.

[Executed interaction qualification](NonModalHudQualification.md) records the
source identity, sequence tests and remaining native/human acceptance.

## Minimap hover expansion (current implementation)

The player-facing minimap grows toward the upper-left from a fixed lower-right anchor when the pointer enters its drawn map, selector or legend. The presentation owner uses a reversible 180 ms SmoothStep transition and a target maximum of 1.50 times the resting size; the shared HUD safe rectangle and occupied upper, lower-left and live action-ring regions cap the actual size, with constrained effective limits available to diagnostics and reported in development output when changed. The controller publishes the animated physical-pixel minimap rectangle together with the information view. The renderer, layer selector, legend, camera footprint, map-to-world mapping, F11 visibility and map click/drag/right-click interactions all use that geometry. Hover retention prevents boundary oscillation; captured map gestures remain owned until button release, including outside the map. Decorative bands and gaps do not block world actions. Resize, DPI/UI scale changes, new sessions, focus loss and nonmonotonic/stalled presentation clocks clear or settle motion. Reduced-motion and Low quality render directly at the final geometry; fixed-tick simulation and visibility filtering are unchanged.

## Contextual Q/E rotation and radial paging

The original camera Q/E bindings remain the default whenever no active contextual owner has priority. During building placement, Q turns the authorized building preview one 90-degree step counterclockwise and E clockwise. The rotation action is initially unbound and can be assigned another permitted key; F3-F9 are retired. During an open item/group radial submenu with more than one real page, Q/E navigate previous/next without rotating the camera. Other menu levels leave Q/E with the camera. The client suppresses camera pan, pitch and rotation bindings mapped to Q/E while placement or an actual paginated ring owns those keys. Other saved camera keys, as well as wheel and drag behavior, retain their existing semantics. Modal/help/settings/pause frames remain blocked at the client boundary.

Focused hover tests verify 30/60/144 Hz motion, mid-transition direction changes, immediate obstacle-driven contraction, current map projection, expanded-only command input and allocation-free steady updates. Real physical-pointer, native D3D12 screenshot and display/DPI acceptance remain separate validation gates; synthetic geometry tests do not replace those checks.
