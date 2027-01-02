# Front Line matches

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

`Front Line` is a match type next to `Annihilation`, which stays the default. Held sectors add points, and the first side that reaches the point goal wins. A destroyed Command Core or a surrender still ends every match.

## Choose it

`New Game` has the row `MATCH TYPE`: Annihilation, or Front Line with 750, 1,500 or 3,000 points. The choice works on every map and for generated maps. It belongs to the match settings (`MatchScenarioSettings.MatchType`, `PointGoal` and `RareFieldPoints`), so saves, replays and restarts keep it. Matches from before the rule for Rare Elements keep their points. Practice lessons always end in their own way.

## Own a sector

The sectors are the ones of the [front layer](ActionableAlertsAndStrategicMap.md#front-line-and-sector-states). `FrontLineSystem` checks them once per second.

| Rule | Value |
|---|---|
| Take a sector | One side is alone in it for 45 seconds and supplies it. Any living unit or building counts, but no trench, wire or wall. |
| Enemy arrives | The 45 seconds start again. The owner stays the same until the other side was alone long enough. |
| Leave a sector | It stays with its owner as long as the owner supplies it. |
| Cut off | Without supply the owner loses it after 45 seconds. Then it belongs to nobody. |

A side supplies a sector when one of its supply providers stands in it or in a neighboring sector: the Command Core, a Refinery, a Supply Depot or a Supply Truck. The provider needs Fuel or Ammunition in stock. A [supply point from the air](AirSupply.md) counts for the sector that it stands in, and needs no way back. It also needs a way back to the Command Core that does not lead through enemy sectors. So a truck in a surrounded sector does not hold it for good.

## Points

Every ten seconds each sector adds one point for its owner. A sector with an expansion, mine or forward base adds two, and so does one with Rare Elements. Two is the most that a sector gives. A [contested field](ResourceDepositsAndExtraction.md#amounts-and-fields) without Rare Elements does not count double. If both sides reach the goal with the same points, the match goes on until one is ahead.

With the default goal of 1,500 points, two equal opponents take about 40 to 50 minutes. In 20 measured matches with five seeds on each of four maps the median was 43 minutes, and 15 of 20 were within 40 to 50:

| Map | Minutes |
| --- | --- |
| Split Basin | 40 to 46 |
| Generated, 3 km and 4 km | 41 to 49 |
| Central Divide | 33 to 36 |

On Central Divide matches end earlier than planned.

## What both sides see

![The front on the minimap](evidence/game-modes/front-on-minimap.jpg)

- The minimap shows `Points own : enemy / goal`.
- The front layer (Front on the minimap, 6 on the situation map) fills own and enemy sectors, names the owner of every sector in the world and marks sectors with double points. The front runs around the own sectors.
- The owner and the points are public. Claims that are not finished, supply and hidden troops are not. A sector is only marked as contested when the player knows of the enemies in it.
- The report after the match shows sectors and points at six moments, under `RESULT`.

## The opponent

Up to three single Rifle Squads take the nearest sectors that nobody holds and that the opponent supplies. The main force goes for enemy sectors as well as for the enemy base. `SectorGoalWeight` sets how much a sector counts against the base. Zero ignores sectors.

## Saves

The authoritative state has the extra part `match.front_line.v1` with owners, claims and points. It is only written in Front Line matches. Annihilation matches, their saves and their checksums stay exactly as they were.
