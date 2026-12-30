# Hold the Line matches

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

`Hold the Line` is a match type next to `Annihilation` and [Front Line](FrontLineMatches.md). The player has a base and a town with a garrison: six Rifle Squads, two Machine Gun Teams, two Anti-Tank Teams, two Main Battle Tanks, a Combat Engineer and a Supply Truck, all with full tanks and full ammunition. After six minutes of preparation ten attacks follow, each one at least as strong as the one before. The enemy has no base.

## Choose it

`New Game` has the row `MATCH TYPE` with Hold the Line in three difficulties. The choice works on every authored and generated map. It belongs to the match settings (`MatchScenarioSettings.MatchType` and `HoldTheLineDifficulty`), so saves, replays and restarts keep it.

The town is the nearest one to the own Command Core. A map without a town uses the nearest village, and a map without both uses the nearest site. When houses close its middle for tanks, the nearest open place counts as its center.

## The attacks

`HoldTheLineRules.Waves` holds the plan as data. The seed of the match only decides the directions, and none comes twice in a row.

| Attack | Units on Standard | Experience |
|---:|---|---|
| 1 | 2 Rifle Squads | None |
| 2 | 3 Rifle Squads, 1 Scout Vehicle | None |
| 3 | 3 Rifle Squads, 1 Machine Gun Team, 1 Scout Vehicle | None |
| 4 | 4 Rifle Squads, 1 Main Battle Tank, 1 Anti-Tank Team | Seasoned |
| 5 | 4 Rifle Squads, 1 Main Battle Tank, 1 Mortar Team | Seasoned |
| 6 | 4 Rifle Squads, 1 Main Battle Tank, 1 Machine Gun Team, 1 Infantry Fighting Vehicle | Seasoned |
| 7 | 6 Rifle Squads, 2 Main Battle Tanks, 1 Anti-Tank Team, 1 Mortar Team | Veteran |
| 8 | 6 Rifle Squads, 2 Main Battle Tanks, 1 Infantry Fighting Vehicle, 1 Mobile Artillery | Veteran |
| 9 | 7 Rifle Squads, 2 Main Battle Tanks, 1 Machine Gun Team, 1 Mortar Team | Veteran |
| 10 | 8 Rifle Squads, 3 Main Battle Tanks, 1 Infantry Fighting Vehicle, 1 Anti-Tank Team, 1 Mobile Artillery | Elite |

The difficulty changes size and time, never the values of a unit.

| | Easy | Standard | Hard |
|---|---:|---:|---:|
| Size of every attack | 70 % | 100 % | 150 % |
| Pause between two attacks | 120 s | 90 s | 60 s |
| Longest time for one attack | 420 s | 360 s | 300 s |

An attack is over when at most a tenth of it is left, or when its time has passed. Survivors go on fighting. The last attack has twice the time.

## Where they come from

The attackers arrive at the edge of the map with full tanks and full ammunition and get no supply afterwards. A Main Battle Tank drives 1,000 m with a full tank. So when the way from the edge is longer than 850 m, they appear on their way with 850 m left. They never appear closer than 500 m to the town or the Command Core. A direction counts only if vehicles reach the town from it.

[The computer opponent](SkirmishOpponent.md) leads them with the same rules as in every other match: mortars, support teams, smoke, assaults on houses, artillery and breaches. It makes no economic decisions, because there is no base.

## How it ends

| Event | Result |
|---|---|
| Attackers stand within 60 m of the center for 30 seconds without a defender there | Lost |
| The Command Core is destroyed | Lost |
| The last attack is beaten or its time is over | Won |

A won match gets a rating from one to five by the share of own units that were lost. The report after the match shows it.

## What the player sees

![The first attack arrives from the southeast](evidence/game-modes/first-attack.jpg)

The minimap shows the number of the next attack, its direction and the time, for example `Attack 4/10 from the west in 1:12`. Two marks show the town and the place from which the announced attack comes. While attackers hold the center alone it counts down to the end. The direction is public, the units and their positions are not.

## Saves

The authoritative state has the extra part `match.hold_the_line.v1`. It is only written in these matches. All other matches, their saves and their checksums stay as they were.
