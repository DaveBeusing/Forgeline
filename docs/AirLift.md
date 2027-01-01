# Air lift

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

The transport helicopter carries four squads over walls, rivers and front lines. It lands them, lets them down on ropes or picks them up. Without squads it carries [loads to the front](AirSupply.md). Its rules are in `AirLift.cs`.

![Two transport helicopters let their squads out](evidence/air-lift/landing.jpg)

| | Value |
| --- | --- |
| Built in | Helipad, after the research `Rotor Flight` |
| Cost | 220 Steel, 135 Electronics, 160 Fuel, 50 Ammunition |
| Health | 300, thin armor |
| Speed | 32 m/s, low at 45 m or high at 110 m |
| Fuel | 220, enough for 440 seconds in the air |
| Weapon | a machine gun in the door, 170 m, for enemies close to the landing place |
| Protection | six [flares](#flares) |

## Orders

Select helicopters, squads or both, and choose an order in the combat ring. One click is enough for the whole way there and back.

| Order | What happens |
| --- | --- |
| `LAND HERE` | Selected squads get in. The helicopter flies to the place, lands and lets everybody out. |
| `ROPE DOWN HERE` | The same, but the helicopter hovers 24 m above the ground, or 14 m above a roof. One squad after the other comes down, 4 seconds each. Useful between houses and trees. |
| `PICK UP HERE` | It lands and takes the nearest squads within 120 m on board. |
| `LAND UNDER FIRE`, `BREAK OFF UNDER FIRE` | Whether it also lands under heavy known fire. Breaking off is the default. |

- **Afterwards** it flies back to where it started. From a pad it also takes fuel and ammunition there. With a queued order it goes on instead.
- **A new order** on the way replaces the old one at once. The squads stay on board.
- **Getting in:** every squad takes the door on its side of the helicopter.
- **Squads that are late** stay behind after 90 seconds.
- **Without passengers** `LAND HERE` only lands it there.

## The landing place

![The places that three helicopters would take](evidence/air-lift/places.jpg)

While the player aims, a circle for every helicopter shows where it would come down. The rules use the same search, so the preview does not promise anything else. A red circle warns about heavy fire from enemies that the own side knows. Enemies that nobody has seen are not part of it.

The search looks up to 120 m around the goal for a free place without water, slopes, houses, buildings, vehicles and other helicopters. If something moves onto the place in the meantime, it looks again. `AirLiftTests` checks 400 goals on each kind of map, also in water, on cliffs, on roofs and beyond the border.

![Squads come down on ropes](evidence/air-lift/ropes.jpg)

## Danger

- **Heavy fire** means that known enemies in reach would take half of its full health within 12 seconds. It checks this on the way and breaks off, until it is 6 m above the ground. Then it lands in any case.
- **Shot down** from 14 m or higher, nobody inside survives. In a lower crash every squad loses 85% of its full strength, so only fresh ones live.
- **Two flak tanks** at the goal stop every landing without support. When a scout has seen them, the helicopter turns around and all four squads live. With `LAND UNDER FIRE` everything is lost.

When it gives up an order, its status names the reason: enemy fire, no landing place, too little fuel or nobody to take along.

### Flares

A missile that comes within 160 m follows the flares instead. One charge burns for 3 seconds and leads other missiles astray in this time as well. It has six charges and gets new ones with the ammunition on a pad. Flares do not help against shells, and not while it stands on the ground.

## Numbers

In 50 of 50 runs on generated maps, four helicopters carry 16 squads over three kilometres with one order, land all of them within 100 m of the goal and fly back. `AirLiftTests` repeats this with two of them.

The computer opponents land squads with it: [Attacks from the air](SkirmishOpponent.md#attacks-from-the-air).

## Saves and replays

Landing, ropes and picking up are part of a move command (`MoveShape.Transport`). The choice for heavy fire is command kind 26. `EveryStageSurvivesSaveAndReplay` compares a match with its replay in each stage.

The reference scenes `HelicopterLanding`, `HelicopterRopes` and `HelicopterPlaces` show the pictures above.
