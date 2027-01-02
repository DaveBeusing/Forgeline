# Procedural strategic geography

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

`ProceduralStrategicLayoutGenerator.Generate` is an offline, headless Game API.
It consumes a completed `TerrainWorld` and the World generation recipe; footprint
admission uses `ITerrainQuery`. It returns a complete qualified layout or ordered
attempt diagnostics, with no partial battlefield on failure. Cancellation throws.
It does not register a scenario, compile terrain, instantiate scenery, change
match rules, or replace either authored battlefield.

## Version 1 profile

Use `geography.strategic.two-player.v1` and
`rules.directorate.strategic.v1`. Terrain/climate profile IDs identify the supplied
producer's terrain; this stage does not resolve or generate their contents.
The complete heightfields are independently bound into output identity.
The recipe must match chunk dimensions, sample count and zero origin exactly.
The existing validators require a zero-origin rectangle. This profile supports
2048..4096 meters per axis and chunks divisible by the 16 m navigation lattice.
Unsupported extents, profiles, versions and options return InvalidInput before
navigation allocation. These limits do not alter the broader World contracts.

Two starts receive 256 m square yards and Command Core positions inside them.
Each side receives finite local Ferrous Ore, Volatiles and Silicates, using the
current Central Divide opening quantities/rates. Six richer contested reserves
and paired Expansion, MiningOutpost and ForwardOperatingBase sites provide
expansion choices. Placement samples every 16 m across the complete reserved
footprint, requiring available finite heights and normals at most six degrees
from vertical. This is a placement admission policy; normal construction rules
still validate each actual building, footprint, material cost and access.

Candidate centers lie on navigation cell centers. Each target examines exactly
289 or fewer offsets within +/-128 m, ordered by squared distance, then Z, then X.
Previously accepted footprints cannot overlap. The Geography domain, stream 1,
indexed by attempt number determines a shared opening shift in 16 m increments.
No shared mutable random sequence or simulation state participates.
At most eight complete candidates are attempted; callers may request 1..8.
Diagnostics identify placement, route, corridor, topology or qualification
rejection. Every retry starts a new candidate without modifying the terrain,
rules, validator thresholds or an already produced layout.

## Version 2 profile

`geography.strategic.two-player.v2` covers maps above 4096 and up to 8192 meters per axis, that is 17..32 chunks. `ProceduralStrategicLayoutGenerator.ProfileFor` returns the profile of a size, and each profile rejects the sizes of the other one. Version 1 is unchanged, so existing maps keep their hashes. The [decision record](adr/LargeGeneratedMaps.md) explains the reasons.

| | Version 1 | Version 2 |
| --- | --- | --- |
| Fronts | North and south | North, center and south, at 20, 50 and 80 percent of the height |
| Distance between the starts | Grows with the map | 1350 m plus 37.5 percent of the width, so the room behind the starts grows instead |
| Sites per side | 3 | 5: one on each front and two behind the start |
| Uncontested deposits per side | One group at the start | The same group, plus two reserves of three deposits in the rear corners |
| Contested deposit groups in the middle | 2 | 3 up to 6 km, 4 above |
| Search radius for a place | 128 m | 384 m |
| Road nodes | At most 2048 | At most 4096 |

The three road corridors must stay apart by at least the height divided by the number of corridors plus two. Each one can be cut without separating the starts. All other gates are the same as in version 1.

## Turned layouts

Some layouts look the same after half a turn around the middle of the map instead of being mirrored. They share one placement, `PlaceTurned`, for all sizes from 2048 to 8192 m:

| Profile | Used for |
| --- | --- |
| `geography.strategic.two-player.small.v1` | maps of 2048 m without a river. Version 1 has no room there and rejected every seed |
| `geography.strategic.two-player.corners.v1` | bases in opposite corners |
| `geography.strategic.two-player.river.v1`, `.two-rivers.v1` | [rivers](GeneratedRivers.md) |
| `geography.strategic.two-player.coast.v1` | [coasts](CoastMaps.md) |
| `geography.strategic.two-player.corners-river.v1`, `.corners-two-rivers.v1` | both |

The seed says in which of the two pairs of corners the bases stand. All audits of this document apply. Two points differ: among equally close cells beside a deposit, the audit of a turned map measures the way to the one toward the base, because a fixed order would favour one side. And a generated map needs only 4 m between its lowest and highest ground instead of 20 m, because flat land is a choice of the player.

## Resource fields

A recipe with `rules.directorate.strategic.v2` places [resource fields](ResourceDepositsAndExtraction.md#amounts-and-fields) instead of single contested deposits. `GeneratedMapRecipe.WithFields` chooses these rules. Maps with version 1 of the rules keep every byte.

- The fields lie along the line that both starts reach equally fast. Two fields at a time look the same after half a turn around the middle of the map. An odd one lies in the middle.
- A field is a square of four lots of 96 m with 32 m between them. Where the ground is scarce, this gap goes away. If there is still no room, the field may lie up to 768 m from its spot instead of 384 m.
- With one river, pairs lie on the banks. With two rivers, they lie where the same search finds room.
- A start only counts as found once its three deposits fit beside it. The earlier rules of version 1 refused the map later.
- A candidate fails if one side has a way to a field that is more than 15 % longer, for any kind of movement, unless an equal partner makes up for it.
- There are up to 32 attempts instead of 8, and the seed moves the starts farther from one attempt to the next.

`ForgeLine.MapCompiler --survey-generated-maps --side 16 --rivers 0 --count 100` counts the seeds that give a valid map. `--fields 0` uses the older rules. Of the seeds 1 to 100:

Out of 100 seeds this many give a valid map. "Corners" are maps whose starts lie in the corners instead of on two sides:

| Size | No river | One river | Two rivers | Corners, no river | Corners, two rivers |
|---|---|---|---|---|---|
| 2 km | 100 | 100 | 100 | 100 | - |
| 3 km | 100 | 100 | 99 | 91 | 100 |
| 4 km | 100 | 100 | 100 | - | - |
| 6 km | 100 | 100 | 100 | 100 | 100 |
| 8 km | 100 | 100 | 100 | - | - |

The rejected ones have ways of too different length to a contested field or to a deposit for expansion. Such a seed needs a new one.
## Navigation and logistics

Deposits contribute conservative 44 m half-extent navigation obstacles. They keep
roads and houses off the ore and belong to the identity of the map, but nothing
stands there. A match therefore uses `BattlefieldDefinition.StandingObstacles`,
which leaves them out, so trucks reach the extractor on a deposit. All road
segments are adjacent refined cells returned by the existing HierarchicalPathfinder;
endpoint projection is disabled. All three existing movement classes must reach
the road endpoints. The retained road geometry uses the Wheeled route. Shared
cells have one keyed node, so intersections are actual graph connections rather
than geometric crossings of unrelated long edges. The bounded graph has at most
2048 nodes and 8192 edges, with fixed 120/s authored capacity. This is a topology
capacity, not measured delivered throughput or vehicle turning qualification.

Northern and southern site routes connect both starts. Their selected central
edges must be distinct and separated by at least one quarter of the map height.
For each, the generator removes the real edge and checks graph connectivity,
then blocks its source cell and requires an ordinary alternate navigation route
for Infantry, Wheeled and Tracked. Site access joins the same graph. This stage
does not infer bridges/fords from arbitrary heightfields or create restorable
strategic infrastructure without a terrain-authored passage contract.

Every candidate runs the unchanged BattlefieldValidator,
BattlefieldOperationalGeographyValidator and StrategicMapAudit. Existing elevation
and restricted-build-geography checks remain required; completely flat terrain
is therefore rejected. Audit hard errors and warnings both reject this profile's
candidate; no warning exceptions are supplied. The successful report still means
NoThresholdViolation, not measured competitive balance or a win-rate guarantee.

## Reservations and identity

The immutable 16 m raster covers the entire world, in Z/X order. Flags may combine:
Construction for start/site yards and existing 114 m mining zones; Resource for
those mining zones; Traffic for every road cell plus one-cell clearance; Obstacle
for unavailable, steep or statically blocked Wheeled cells. Bounds overlap is
conservative. `IsReserved` checks every touched cell and excludes out-of-world
footprints. None is available for subsequent scatter, subject to its own terrain
and placement policy. No renderer or visual instance is created.

Payload type 0x534c0001, schema 1, uses exact finite IEEE-754 bit patterns as
little-endian integers. The ordered payload includes map revision/dimensions,
starts/core positions/yards, resources including rates/quantities, sites, sorted
road nodes/edges including costs/capacities, obstacles and the reservation raster.
Objectives are derived exactly from starts; empty world-object/crossing arrays
and terrain visual bindings are fixed by the immutable geography profile.
An appended SHA-256 binds all supplied terrain height samples, including duplicated
chunk borders, in sorted chunk Z/X, then local Z/X order. Each chunk prefixes its
signed coordinates and sample count. The recipe binds chunk size. Payload blocks
are at most 65536 bytes, with sequential stable IDs, wrapped by the existing
World gameplay fingerprint. This identity covers this stage plus its terrain,
not a future full compiler output or registered map artifact. Decoration remains
outside gameplay identity. Floating-point evaluation still requires separate
cross-platform qualification.

Returned BattlefieldDefinitions are defensive copies. Caller mutation cannot
change the retained layout or its fingerprint. Existing runtime artifact formats,
terrain recipes, registries, savegames and replays are unchanged. Map-compiler
integration with a procedural landform producer remains a separate boundary.

## Reproduction

```powershell
dotnet test --project tests/ForgeLine.Game.Tests/ForgeLine.Game.Tests.csproj --configuration Release --no-build -- --filter-class ForgeLine.Game.Tests.ProceduralStrategicLayoutTests --parallel none
```

The suite covers several seeds, repeat canonical bytes, terrain-bound identity,
defensive copies, real road-cell geometry, build/resource reservations, unknown
profiles and mismatched extents, bounded flat-terrain rejection, a dividing wall,
unusable slopes and cancellation. Authored map/audit, navigation parity and
save/replay regression remain separate unchanged tests. Full required build-test,
normal terminal-match qualification and native graphics acceptance remain
separate from these headless layout checks.
