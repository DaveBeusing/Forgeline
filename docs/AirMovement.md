# Air movement

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

`AirMovementSystem` moves everything that flies. It runs in the movement phase next to `GroundMovementSystem` and before the spatial index. A unit flies when its definition has a `Flight` value. It then has no `GroundMovement`, no route and no place in a movement group on the ground.

No unit of the game flies yet. The first one arrives with the reconnaissance drone.

## Two kinds of flight

| Kind | `MinimumSpeed` | Behavior |
| --- | --- | --- |
| Hovering | 0 | Stops at the target and stays there. Slides sideways slowly until its nose points the right way. |
| Forward flight | above 0 | Never stops. Flies over the target and then circles around it. |

An aircraft that gets a target inside its turning circle first flies on and turns when it can reach the target.

## Height

Every unit flies low or high. `SetFlightHeightCommand` switches between the two while orders and queues continue.

Height is measured from the flight surface. This is a smooth surface over the terrain that rises gently before each hill, so a unit neither jumps nor hits a slope. The hard floor is 40 m above the ground (`AirMovement.MinimumClearanceMeters`). Every tree, house, chimney and building is lower than that, and a test checks the houses and buildings.

`ClimbRate` must be at least a quarter of `MaximumSpeed`. Otherwise a unit could not follow the surface, and the constructor rejects it.

## Distance between units

Units look six seconds ahead. When two would come too close, one of them changes to another layer. Layers are 12 m apart. The unit that climbs more slowly keeps its way, and at the same climb rate the one with the lower entity index does. If the time is too short, the other unit also turns or slides to the side.

This is not a guarantee. In 20 random flights with 200 units each, 19 had no contact, and in one two units overlapped by 9 cm for one tick. When 200 units fly through one point at the same time, a few brush each other for a tick or two. Contact causes no damage.

Hovering units that are sent to one point spread around it.

## Border

Targets keep a distance from the border that leaves room for the turn. A target beyond it moves inside.

## Orders

Move, queue, patrol, stop, formation, facing and line work as on the ground. A group keeps the speed of its slowest unit until it arrives. A new single order ends that.

There is no order to follow a unit, on the ground or in the air.

## Fuel

Flying uses fuel by time (`FuelPerSecond`), also while waiting. When the fuel is just enough for the way to `AirHome` plus a reserve, the unit drops its orders and returns. An order on the way back is replaced by the return again. The home is the place where the unit was created, until airfields and landing pads exist.

Without fuel a unit sinks to the ground and stays there. It starts again when it has fuel and an order.

Flying units are not supplied by trucks and depots on the ground.

## The rest of the game

- Flying units have `SpatialMobility.Airborne`. Placement, exits, traffic and ground collision skip them.
- Shells that burst on the ground do not hit units in the air.
- Radar, sight and sound have their own rules for units in the air. See [Detection in the air](BattlefieldIntelligence.md#detection-in-the-air).
- Weapons still treat them like any other unit. That changes with combat in the air.

## Saves and replays

The switch between low and high is recorded as command kind 19. State in the air is rebuilt from the commands and is part of the checked state. A match without flying units has the same content identity and the same state hashes as before.

## Cost

200 units on 8,192 m take about 0.6 ms per tick on one core and allocate nothing (`AirMovementBenchmarks`). The first tick with a flying unit also builds the flight surface, which takes about 50 to 70 ms on 8,192 m.
