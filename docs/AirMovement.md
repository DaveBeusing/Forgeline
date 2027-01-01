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

Height is measured from the flight surface. This is a smooth surface over the terrain that rises gently before each hill, so a unit neither jumps nor hits a slope. The hard floor is 40 m above the ground (`AirMovement.MinimumClearanceMeters`). Every tree, house, chimney and building is lower than that, and a test checks the houses and buildings. The only exceptions are the [landmarks](RealPlaces.md#landmarks) of real places. The surface rises towards them like towards a hill, until the lowest flight clears the roof by 4 m, and it stays like that when they collapse.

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

Aircraft that never stop attack, patrol and escort in [flights](AirFlights.md).

## Fuel

Flying uses fuel by time (`FuelPerSecond`), also while waiting. When the fuel is just enough for the way to `AirHome` plus a reserve, the unit drops its orders and returns. An order on the way back is replaced by the return again. The home is the place where the unit was created. For a helicopter it is the nearest [landing pad](#helicopters-and-landing-pads) of its side.

With a `LandingOrder` a hovering unit goes down at a place and stays there. Drones use it at the end of a flight.

Without fuel a unit sinks to the ground and stays there. It starts again when it has fuel and an order.

Flying units are not supplied by trucks and depots on the ground.

## Helicopters and landing pads

![A Helipad on the right, a Field Helipad on the left and a squad of engineers between them](evidence/helipad/pads.jpg)

A **Helipad** produces helicopters and serves them. A **Field Helipad** only serves them, costs half and can stand near own troops. Both need the research `Rotor Flight`, and both have one landing place. The values are in [Landing pads](BuildingPlacementAndConstruction.md#landing-pads).

A unit with the role `Helicopter` has a `Helicopter` component. `HelipadSystem` leads it through these steps:

| Step | What happens |
| --- | --- |
| `Free` | It follows its orders. It turns back when the fuel is just enough for the way, or with less than 10% of its ammunition. |
| `Queued` | All pads are taken. First come, first served. It hovers for 10 s and then lands on free ground next to the pads. |
| `Inbound` | It has a pad and flies to it. Nobody keeps a pad from more than 400 m away. |
| `Landing` | It goes down on the deck. |
| `Service` | It takes fuel and ammunition from the stock of the pad, 15 s for an empty tank. |
| `Ready` | It is full and stays until it gets an order or somebody else needs the pad. |
| `Parking`, `Parked` | It lands or stands on free ground with the engine off. A Supply Truck can fill it there. |

- **Fuel:** a helicopter with less than 35% fuel does not take off. The pumps of a pad need power. The status line and the tooltip name the reason: `NO TAKE-OFF WITHOUT FUEL`, `PAD WITHOUT POWER`, `PADS TAKEN` or `NO HELIPAD`.
- **Orders:** an order during the service is kept. The helicopter fills up first and then follows it. Without ammunition in the stock it still leaves.
- **Supply:** trucks fill the stock of a pad with Fuel, Ammunition and Steel, and conveyors reach the Helipad too.
- **Loss:** a helicopter on a destroyed pad loses 60% of its full health. Everybody on the way there looks for another pad. Without any pad left, helicopters land before the tank is empty.
- **Free ground:** `LandingGround` looks up to 220 m around for a level place without water, houses, buildings, units and loading lanes.

The [transport helicopter](AirLift.md) and the [gunship](Gunship.md) are in the build list. `HelipadTests` use one of their own.

Aircraft that never stop use an [airfield](Airfield.md).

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
- Helicopters lean, sway and stir up dust, see [Helicopter motion](HelicopterMotion.md).
- On the map, on the minimap and on the unit markers of the tactical view a small roof above the symbol marks everything that flies. It is a shape and not a color, so it works in every color mode. Units in the air and on the ground form separate groups.
- A contact without an identification shows the usual contact symbol with the roof, a circle on the ground and the tooltip `AIR CONTACT`. It has no line, because its height is not known. A contact that was only heard gets a circle of 64 m. When nobody sees or hears it any more, everything about it fades within three seconds.
- `AIR ATTACK` warns about known enemies in the air. See [Air attack warning](ActionableAlertsAndStrategicMap.md#air-attack-warning).

All of it reads the snapshot of the own side, so nothing that is still hidden can be seen this way.

## Saves and replays

The switch between low and high is recorded as command kind 19. State in the air is rebuilt from the commands and is part of the checked state. A match without flying units has the same state hashes as before.

## Cost

200 units on 8,192 m take about 0.6 ms per tick on one core and allocate nothing (`AirMovementBenchmarks`). The first tick with a flying unit also builds the flight surface, which takes about 50 to 70 ms on 8,192 m.
