# Ground-attack aircraft

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

The ground-attack aircraft breaks a strong position or a convoy with one blow and then needs time. The rules are in `GroundAttack.cs`, the way to the target is in [Air flights](AirFlights.md).

![Two ground-attack aircraft drop their bombs on a convoy](evidence/ground-attack/bombs.jpg)

| | |
| --- | --- |
| Built in | [Airfield](Airfield.md), after the research `Jet Power` |
| Price | 480 Steel, 320 Electronics, 190 Fuel, 140 Ammunition: about 2.8 battle tanks |
| Strength | 420 health, armour against light flak, 85 m/s, no flares |
| Service | 70 seconds on a stand |

## Loads

The crew hangs one load below the wings. Choose it in the combat ring.

| Order | Load | Made for |
| --- | --- | --- |
| `LOAD BOMBS` | 4 large bombs, 420 damage each within 26 m | Buildings and bridges. The default. |
| `LOAD SMALL BOMBS` | 20 small bombs, 110 damage each within 11 m | Everything in an area |
| `LOAD ROCKETS` | 8 rockets, 250 damage each within 8 m | Vehicles |

- **On the ground** the crew changes the load at once. What was below the wings goes back into the stock of the airfield.
- **In the air** nothing changes. The aircraft gets the new load after its return.
- **The gun** in the nose has 300 rounds and fires at whatever is ahead, first at the target of the flight.

## The attack

- **Bombs** leave the aircraft early and fall with its speed. They hit in a line across the target. A strike puts them close together, an attack along a line spreads them over about 100 m.
- **Rockets** leave one after the other between 340 m and 110 m before the target. They lead a vehicle that drives.
- **Large bombs leave craters** that give soldiers cover. Small bombs and rockets do not.
- **Trenches** and other cover protect against the splinters as they do against artillery.
- **Below 35 % health** the crew breaks off and brings its load home.

![Rockets on their way to a convoy](evidence/ground-attack/rockets.jpg)

![Bombs at night](evidence/ground-attack/bombs-night.jpg)

![The wreck of a ground-attack aircraft after it has hit the ground](evidence/ground-attack/wreck.jpg)

## On the ground below

The player gets the usual warning `AIR ATTACK` with the direction. Squads that know of an aircraft on its way to them run into cover when it is closer than 600 m, before the first bomb falls. A squad that has to stay in its place does not run.

## Numbers

| Measured | Result |
| --- | --- |
| Two aircraft with bombs attack a bridge | destroyed |
| One aircraft with bombs attacks a bunker | destroyed |
| Two flak tanks and a launcher stand along the way of two aircraft | 34 of 50 flights stopped, 54 of 100 aircraft lost |
| Damage for the same price as artillery over 30 minutes, ten fights | bombs 7.39, artillery 7.35. Rockets and small bombs about 5.9 |

`GroundAttackTests` checks the fights, the line of the hits, the craters, the loads and the cover.

The computer opponents use it against launchers, guns and industry: [Attacks from the air](SkirmishOpponent.md#attacks-from-the-air).

## Saves and replays

The choice of the load is command kind 29. `AnAttackWithRocketsSurvivesSaveAndReplay` compares a match with its save and its replay in the middle of an attack.

The reference scenes `GroundAttackBombs`, `GroundAttackRockets` and `GroundAttackWreck` show the aircraft over a convoy and after a hit.
