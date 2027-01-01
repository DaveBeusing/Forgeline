# Fighter

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

The fighter protects the own aircraft and helicopters and hunts those of the enemy. It carries nothing for targets on the ground. The rules are in `AirCombat.cs`, the ways are in [Air flights](AirFlights.md).

![A fighter launches a missile at another one](evidence/fighter/missile.jpg)

| | |
| --- | --- |
| Built in | [Airfield](Airfield.md), after the research `Jet Power` |
| Price | 385 Steel, 310 Electronics, 160 Fuel, 115 Ammunition: about 2.4 battle tanks |
| Strength | 260 health, 120 m/s, 1 charge of flares, 6 minutes in the air |
| Missiles | 6 with 170 damage each, 120 to 700 m, up to 35° beside the nose, after 0.8 seconds on the target |
| Gun | 200 rounds with 14 damage each, up to 260 m straight ahead |
| Service | 45 seconds on a stand |

## Tasks

- **Patrol** holds an area of 800 m around a place. The fighters take on every enemy in the air that their side knows of there, follow it for up to 1,200 m from the place and come back.
- **Escort** does the same around a flight or a helicopter and moves with it.
- **Strike** at something in the air intercepts it. Over a target on the ground a fighter patrols instead.

Several fighters spread over several targets. Aircraft and helicopters come before drones.

## A fight

| Step | What the pilot does | Status |
| --- | --- | --- |
| Approach | flies to where the target will be and launches up to two missiles at a time | `CLOSES IN` |
| Turn | flies on for 1.5 to 4.5 seconds when the target is beside or behind it and close, then turns back | `GAINS DISTANCE` |
| Gun | stays behind a target within 260 m | `FIRES THE GUN` |
| Evade | turns across the way of a missile that is closer than 260 m | `EVADES A MISSILE` |
| Break off | flies home below 35 % health or without missiles and rounds | |

Everything follows from places, speeds, weapons and what the own side knows. The time before a fighter turns back depends on who fights whom and on the tick, so that two of them do not circle for ever. A replay gives the same fight.

A fighter sees 450 m on its own, but its missiles reach 700 m. An own radar, a drone or a squad below therefore gives it the first shot.

![A fighter behind another one](evidence/fighter/chase.jpg)

## Airspace over the sectors

The [front layer](ActionableAlertsAndStrategicMap.md#airspace) shows who could stop aircraft over a sector.

## Numbers

| Measured | Result |
| --- | --- |
| One to three fighters meet as many others, 200 fights of up to 150 seconds | 66 won, 55 lost, 79 without a winner |
| The same with an own radar in reach of the place | 145 won, 55 lost: 73 % |
| Two fighters on patrol, two ground-attack aircraft seen 10 seconds before the attack | hit before the attack in 8 of 8 cases |
| One fighter hunts a transport helicopter | without an escort it lives in 0 of 6 cases, with two fighters in 6 of 6 |
| Sixteen fighters in one fight | the flying, leading and firing cost about 0.3 ms per tick. The whole tick takes 1.1 to 1.4 ms longer, half of it for the sight of sixteen more units |

A fight without a winner means that both sides still have as many fighters, or that both broke off.

`FighterTests` checks the fights, the interception, the escort, the cost and a save in the middle of a fight. With `FORGELINE_ROUNDS=200` it runs the 200 fights of the table. `FighterViewTests` and `SectorControlTests` check the display.

The computer opponents use it against aircraft they know of: [Attacks from the air](SkirmishOpponent.md#attacks-from-the-air). The reference scenes are `FighterMissile`, `FighterChase` and `FighterAirspace`.
