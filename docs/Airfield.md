# Airfield

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

The airfield is the base of everything that cannot hover. It is the largest building of a side: a landmark, and a target for artillery. The rules are in `Airfields.cs`, `AirfieldGeometry.cs`, `AirfieldSites.cs` and `RunwayDamageSystem.cs`.

![An airfield with its runway, four stands, the tower and the fuel store](evidence/airfield/field.jpg)

| | |
| --- | --- |
| Built after | the research `Jet Power` (Radar, after Rotor Flight) |
| Price | 520 Steel, 260 Electronics, 25 s |
| Power | 60 |
| Size | 72 m × 224 m, with a runway of 220 m × 24 m and four stands |
| Strength | 1,800 health |

It builds the [fighter](Fighter.md) and the [ground-attack aircraft](GroundAttackAircraft.md). `AirfieldTests` use an aircraft of their own.

## Where it can stand

While the player looks for a place, the game marks up to four suitable ones near the Command Core and shows the runway with the direction in which everybody lands.

| Rule | Reason on the screen |
| --- | --- |
| The ground below the whole field differs by at most 1.5 m. | `GROUND NOT LEVEL` |
| It is in an own building area, or within 700 m of an own Command Core. | `TOO FAR FROM THE COMMAND CORE` |
| Behind the runway are 100 m of map, and 420 m on the side from which aircraft land. | `NO ROOM FOR THE APPROACH` |

![The plan of an airfield and three other suitable places](evidence/airfield/plan.jpg)

The field lies on its highest place. A bank of stones fills the rest.

### Generated maps

| Map | Starts with a suitable place |
| --- | --- |
| 8 chunks, 100 seeds | 198 of 198 |
| 12 chunks, 100 seeds | 200 of 200 |
| 16 chunks, 100 seeds | 168 of 168 |
| 12 chunks with towns, 100 seeds | 199 of 200 |

The missing numbers are seeds that the map check rejects for other reasons. A side without a place can still use aircraft, see [Without an airfield](#without-an-airfield).

## From the air to the stand and back

All aircraft land and start in the same direction and roll back on one taxiway, so two of them never meet head-on. Only one is on the runway at a time.

| Step | What happens |
| --- | --- |
| `Free` | It follows its orders. It turns back when the fuel is just enough for the way, or after 4 seconds without an order. |
| `Queued` | It circles 420 m away until a stand and the runway are free. |
| `Landing` | It turns to the runway, flies the last 300 m straight, touches down and brakes. |
| `TaxiIn` | It rolls to its stand. |
| `Service` | It takes fuel and ammunition from the stock of the field and is repaired for steel. A full service takes 40 seconds. |
| `Ready` | It is full and waits for an order. |
| `TaxiOut`, `TakeOff` | It rolls to the runway and starts. |

- **Who is first:** aircraft that are low on fuel land first. After that the one that has waited longest lands or starts.
- **Orders:** an order during the service is kept until the aircraft is ready. Attacks, patrols and escorts are [flights](AirFlights.md).
- **Supply:** trucks bring Fuel, Ammunition and Steel to the loading dock next to the fuel store. Conveyors do not reach the field.
- **Without power** the pumps stand still, and without fuel nobody starts. The tooltip and the status line name the reason.
- **A destroyed field** takes 60% of the full health from every aircraft on it. Everybody else flies to the next one.

Eight aircraft used one runway for 20 minutes in a test. Each landed four or five times, none was lost, and two never came closer than 11.7 m to each other.

## Holes in the runway

A shell of artillery that hits the runway leaves a hole. One hole is easy to avoid. Two of them close the runway until enough are filled.

- The crew fills one hole after the other, 30 seconds and 25 steel each. It stays under cover for 8 seconds after a hit.
- Up to four squads of engineers within 150 m help. Each of them works as fast as the crew.
- A second shell in the same place opens the hole again.
- Everybody who can see the field sees the holes. They get smaller while they are filled.

## Without an airfield

When a side has no airfield, or when all stands stay taken and the fuel runs low, an aircraft flies over the border of the map. It is served there from the stock of the Command Core for one and a half times the price and is away for at least 30 seconds.

## Saves and replays

Everything about aircraft and holes is part of the saved match. `ABuiltFieldServesAircraftIsHitByArtilleryAndSurvivesSaveAndReplay` compares a match with its save and its replay.

The reference scenes `Airfield`, `AirfieldPlan` and `AirfieldStates` show the pictures. The model is described in [Directorate building assets](DirectorateBuildingAssets.md#airfield).
