# Air movement

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

`AirMovementSystem` moves everything that flies. It runs in the movement phase next to `GroundMovementSystem` and before the spatial index. A unit flies when its definition has a `Flight` value. It then has no `GroundMovement`, no route and no place in a movement group on the ground.

The [recon drone](CombatOrdersAndReadiness.md#recon-drone) is the first unit that flies.

## Two kinds of flight

| Kind | `MinimumSpeed` | Behavior |
| --- | --- | --- |
| Hovering | 0 | Stops at the target and stays there. Slides sideways slowly until its nose points the right way. |
| Forward flight | above 0 | Never stops. Flies over the target and then circles around it. |

An aircraft that gets a target inside its turning circle first flies on and turns when it can reach the target.

## Height

Every unit flies low or high. `FLY LOW` and `FLY HIGH` in the combat ring give the `SetFlightHeightCommand`, which switches between the two while orders and queues continue.

Height is measured from the flight surface. This is a smooth surface over the terrain that rises gently before each hill, so a unit neither jumps nor hits a slope. The hard floor is 40 m above the ground (`AirMovement.MinimumClearanceMeters`). Every tree, house, chimney and building is lower than that, and a test checks the houses and buildings.

`ClimbRate` must be at least a quarter of `MaximumSpeed`. Otherwise a unit could not follow the surface, and the constructor rejects it.

## Distance between units

Units look six seconds ahead. When two would come too close, one of them changes to another layer. Layers are 12 m apart. The unit that climbs more slowly keeps its way, and at the same climb rate the one with the lower entity index does. If the time is too short, the other unit also turns or slides to the side.

This is not a guarantee. In 20 random flights with 200 units each, 19 had no contact, and in one two units overlapped by 9 cm for one tick. When 200 units fly through one point at the same time, a few brush each other for a tick or two. Contact causes no damage.

Hovering units that are sent to one point spread around it.

## Drones on a link

A definition with a `Link` belongs to another unit, which starts it (`LaunchedDrone`). `DroneSystem` keeps such a unit inside the range of the link, brings it back in time and removes it after the landing. `DroneLink` holds team, end of the flight, task and place. `DroneLauncher` on the team holds the active drone and how far a replacement is. The tasks are part of a move command (`MoveShape.Drone`), so older replays keep their exact text.

60 drones that circle at the same time take about 2 ms per tick with everything around them.

## Border

Targets keep a distance from the border that leaves room for the turn. A target beyond it moves inside.

## Orders

Move, queue, patrol, stop, formation, facing and line work as on the ground. A group keeps the speed of its slowest unit until it arrives. A new single order ends that.

`PROTECT` lets units stay with another one, on the ground and in the air.

## Fuel

Flying uses fuel by time (`FuelPerSecond`), also while waiting. When the fuel is just enough for the way to `AirHome` plus a reserve, the unit drops its orders and returns. An order on the way back is replaced by the return again. The home is the place where the unit was created, until airfields and landing pads exist.

With a `LandingOrder` a hovering unit goes down at a place and stays there. Drones use it at the end of a flight.

Without fuel a unit sinks to the ground and stays there. It starts again when it has fuel and an order.

Flying units are not supplied by trucks and depots on the ground.

## The rest of the game

- Flying units have `SpatialMobility.Airborne`. Placement, exits, traffic and ground collision skip them.
- Shells that burst on the ground do not hit units in the air.
- Radar, sight and sound have their own rules for units in the air. See [Detection in the air](BattlefieldIntelligence.md#detection-in-the-air).
- Only weapons with a target class for the air reach them. See [Combat](#combat).

## Combat

- `TargetClass` has `Drone`, `Helicopter` and `Aircraft`. The [flak tank](CombatOrdersAndReadiness.md#flak-tank) reaches all of them. Rifles and machine guns hit drones and helicopters with a small chance, and they are not part of the [air defence settings](CombatOrdersAndReadiness.md#fire-policy).
- The range counts in space, so height costs range.
- `AirAccuracy` gives bullets a chance to hit a target in flight. It falls with the angle that the target covers each second. A target that crosses is therefore harder to hit than one that comes closer. The result depends only on shooter, target and tick, so a replay gives the same one.
- `AirBurst` lets shells burst next to the target. All enemies in flight around it take damage, less towards the edge, and the own side takes none. A miss still bursts there, but the target itself stays unharmed.
- `TraverseRadiansPerSecond` gives a gun a real turning speed (`GunMount`). It fires only when it points at its target, so attacks from two sides at once are harder to stop.
- `GroundRangeMeters` is a shorter range against the ground.
- Shells are aimed at the place where the target will be if it keeps its speed. Targets on the ground are aimed at as before.
- At a third of its health or less, a unit flies at 70% of its speed, but never below its minimum speed. The fuel reserve for the way back takes this into account.
- A unit that is shot down falls in the direction of its flight (`FallingWreckSystem`). It cannot leave the map. Where it comes down it damages both sides within twice its radius, with half of its full health in the middle and an eighth at the edge. The wreck stays there and burns.

## On the screen

- A line leads from the unit straight down to the ground and ends in a circle, in the color of its side. In the overview the symbols replace both.
- The preview of a move order shows the way in a straight line, the height at the target and, for units that never stop, the circle in which they wait there.
- Smoke of a damaged unit stays behind it in a trail.
- On the map, on the minimap and on the unit markers of the tactical view a small roof above the symbol marks everything that flies. It is a shape and not a color, so it works in every color mode. Units in the air and on the ground form separate groups.
- A contact without an identification shows the usual contact symbol with the roof, a circle on the ground and the tooltip `AIR CONTACT`. It has no line, because its height is not known. A contact that was only heard gets a circle of 64 m. When nobody sees or hears it any more, everything about it fades within three seconds.
- `AIR ATTACK` warns about known enemies in the air. See [Air attack warning](ActionableAlertsAndStrategicMap.md#air-attack-warning).

All of it reads the snapshot of the own side, so nothing that is still hidden can be seen this way.

## Saves and replays

The switch between low and high is recorded as command kind 19. State in the air is rebuilt from the commands and is part of the checked state. A match without flying units has the same state hashes as before.

## Cost

200 units on 8,192 m take about 0.6 ms per tick on one core and allocate nothing (`AirMovementBenchmarks`). The first tick with a flying unit also builds the flight surface, which takes about 50 to 70 ms on 8,192 m.
