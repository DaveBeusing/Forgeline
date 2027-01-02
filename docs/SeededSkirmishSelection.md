# Seeded skirmish selection

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

## Player flow

New Game starts with Authored Map. Its existing scenario order, Practice entries, seed adjustment, default selection and Enter-to-start behavior remain available. The map-source choice follows the authored seed row, preserving the original detail row coordinates and focus. Tab reaches that choice; Left/Right, Enter or a pointer click switches to Generated Map.

Generated Map accepts an unsigned 64-bit seed: decimal 0..18446744073709551615 or an explicit 0x prefix followed by 1..16 hexadecimal digits. Unprefixed hexadecimal, signs, separators, whitespace in typed input and overflow are rejected. The editor retains decimal/hex spelling when copying; pasted text is trimmed and bounded. Ctrl+A selects the seed, text replaces that selection, Backspace removes characters, and Ctrl+C/V copy/paste. Dedicated Randomize, Copy and Paste rows are reachable by pointer, Tab, Up/Down and wheel. Randomize chooses an explicit new ulong; it never silently retries failed seeds.

### Choices for a generated map

| Row | Choices | Stored in `GeneratedMapRecipe` as |
| --- | --- | --- |
| Preset | Open Land, River Towns, Winter Forest, Factory Belt, Desert Hills | fills all rows below up to Start Positions |
| Map Size | 2048, 3072, 4096, 6144 or 8192 m square | chunks and [geography profile](ProceduralStrategicGeography.md) |
| Profile | Countryside, Town, Industry, Nature | [settlement profile](ProceduralSettlements.md), none for Nature |
| Settlements | few, normal, many | `SettlementDensityPermille` 500, absent, 1750 |
| Climate | summer, winter, autumn, desert | [biome profile](MapClimates.md), which only changes the picture |
| Forest | light, normal, dense | `ScatterDensityPermille` 350, 650, 1000 |
| Hills | flat, normal, high | hill and ridge height 8/8, 18/24, 26/34 m |
| Water | none, one or two rivers, or a coast | [river profiles](GeneratedRivers.md), [coast profile](CoastMaps.md) |
| Start Positions | opposite sides, opposite corners, random | geography profile; for random the seed decides |

The same choices and the same seed always give the same map. With the usual choices the recipe writes the same bytes as before, so older maps, saves and replays keep their identity. For the two large sizes, the footer names the recommended memory and the expected preparation time if the computer has less than 12 or 16 GB of memory or fewer than eight processor threads. The size stays available. Player count is fixed to two.

**Random Combination** sets every row and a new seed. It leaves out the two large sizes and sizes that the computer is too small for.

**Preview:** after the validation, a picture of the map stands beside the rows. `GeneratedMapPreview` paints it from the compiled package with the same `MapChart` as the situation map: relief, water, forest, roads and buildings, then the deposits and both bases with their numbers. North is at the top. Every new choice removes the picture until the next validation.

**Saved maps:** up to ten maps with a name of at most 24 characters. The Saved Map row steps through them and takes over seed and choices. Without a typed name, the preset or profile and the seed become the name. Saving under a known name replaces that map. The saved maps and the last validated choices lie in `map-choices.json` beside the saves. A damaged file or entry is left out and never blocks the menu.

**When no valid map results,** the message names the choice that most likely stands in the way: fewer settlements, lower hills, fewer rivers, other start positions, or another seed or size.

Both map kinds have a Time of Day row: clear day, overcast, dusk or night. On generated maps it follows the choices above; on authored maps it stands above the map-source choice. It changes only the [picture](Graphics.md#match-daylight), can be changed after validation, and is kept by saves, replays and Restart.

**Groups:** the rows of a generated map stand under the tabs Place, Conditions, Templates and Check. A click on a tab goes to the first row of its group. Tab, Up and Down pass through all rows as before, and the tab follows. The list moves only when the focus reaches its edge.

Validate Map performs preparation without constructing a match. Generating, Verifying, Cancelling, Ready and failure states are distinct; progress is indeterminate rather than a fabricated percentage. The seed and the choices cannot change while preparation owns a worker. Escape or Cancel requests cooperative cancellation and keeps pumping the frontend until the worker completes. Failure preserves the editable configuration and allows a retry. Completing validation never starts gameplay automatically: a new Start action is required.

Before Start, the menu displays generator version and a gameplay-hash prefix. Full gameplay and visual SHA-256 values are available as four labelled 16-character rows each. Focus scrolling uses the same bounded geometry as rendering and pointer hit-testing; it keeps actions and hashes reachable at high DPI and small supported resolutions. New labels and feedback use English and German resource tables.

## Ownership and verified content

NewGameSelectionController uses the existing ClientSessionLoadingCoordinator for one dedicated preparation owner. It calls GeneratedMapCompiler, writes a temporary package, publishes its cache directory and reloads through GeneratedMapPackage.Load with the startup catalog's ContentSignature and expected manifest hash. CPU terrain-material qualification uses TerrainVisualProfileResolver.CreateEnvironment, including its existing closed-edge query adapter. No terrain, strategic layout, scatter or hash algorithm is implemented in the UI.

Packages live below %LOCALAPPDATA%/FORGELINE/Saves/generated-maps/<manifest SHA-256>. Directory names are restricted to lowercase 64-character SHA-256 identities. A temporary sibling is published only after export completes; an existing identity is verified instead of overwritten. The loader's bounded files, fixed filenames, version/profile checks, reparse-point rejection, regeneration and integrity gates remain mandatory. There is no directory scan that registers packages as authored scenarios.

The controller transfers only the verified composition identity and manifest hash to the normal client session request. New Game, Load and Restart resolve that exact cached package against the current host asset identity. Save restoration performs an additional bounded save read on the construction owner to select its required package before normal reconstruction; it does not trust a saved path. Missing/tampered packages, asset conflicts and incompatible generator versions fail without substituting an authored map. Copying a save without its required package is therefore insufficient; preserve its generated-maps cache when backing up saves.

CPU terrain profiles and copied chunk-decoration snapshots are prepared before match construction, on the construction owner. The normal PresentationExtractor receives the existing IChunkDecorationProvider, and ClientRenderHost passes the prepared TerrainPresentationProfile into the existing TerrainRenderer constructor. Renderer implementation, shaders, residency policies and gameplay authority remain unchanged. Generated decoration creates no simulation entity, picking target or saved WorldObject. No graphics API or mutable frontend model is accessed by the worker.

Authored and Practice sessions continue through ScenarioRegistry's pinned allowlist. Generated restart/save identity includes the exact original map package. The existing session-loading loop, scheduler ownership, cancellation, first gameplay Present and disposal gates remain in charge of activation.

## Limits and qualification

Valid recipe bounds do not guarantee that a seed qualifies. Existing resource-opening, elevation and strategy audits may reject a seed/size combination, especially the smallest size. Terrain material palettes must also satisfy the existing four-layer contract. The UI reports rejection and leaves the configuration available; it does not relax audits, choose a replacement seed or start a partial match. Cancel waits for bounded non-interruptible CPU sections to complete; no worker is forcibly terminated.

SeededSkirmishTests cover decimal/hex limits, invalid/oversized input, actual controller actions, pointer/focus/scroll geometry, keyboard mode switching, bounded text order/repeat/suppression, cancellation, failure/retry, stale candidates, exact generated save/restart identity, missing cache and asset conflicts. Existing authored/frontend, session, Input and Windows-platform regressions are retained unchanged.

SkirmishChoiceTests cover the presets, the effect of every choice on the preview, every row by keyboard and pointer at 1280 x 720 with 200 % scale, saved maps, damaged files and both languages.

SeededSkirmishNativeTests capture 21 WARP cases per language: authored, seed editing, choices, generation progress, invalid input, ready and complete gameplay hash at 1280x720 / 96 DPI / scale 1, 1280x720 / 192 DPI / scale 2 and 3440x1440 / 96 DPI / scale 1. Captures require repeated pixel equality, complete font output and matching published geometry. FORGELINE_SEEDED_CAPTURE_ROOT optionally retains PNGs in both languages and qualification.json; FORGELINE_SEEDED_CAPTURE_ASSETS names prepared runtime assets for the menu with its panels and the map preview; FORGELINE_QUALIFICATION_SOURCE labels their source. These are structural software-renderer checks with a synthetic host asset signature. Physical GPU gameplay, production-asset appearance, live clipboard contention and full packaged interaction remain separate acceptance work.

CI runs the selection/session and native view contracts alongside existing generated-map and frontend gates. The normal match-terminal gate remains required. Current source, build/test results and complete build-test status are recorded in the pull request; historical evidence is not presented as current visual approval.
