# Air supply

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

A transport helicopter carries loads on a rope below it to troops that no truck reaches. Every load comes out of a real stock and becomes a small supply point where it is set down. The rules are in `AirSupply.cs`.

![A transport helicopter with ammunition below it](evidence/air-supply/load.jpg)

## Orders

Select transport helicopters without passengers and choose a load in the combat ring. Then click the place.

| Order | What happens |
| --- | --- |
| `DELIVER AMMUNITION` | 96 Ammunition |
| `DELIVER FUEL` | 96 Fuel |
| `DELIVER REPLACEMENTS` | 62 Steel and 34 Electronics for soldiers who are lost and vehicles that need repairs |
| `DELIVER STEEL` | 96 Steel for field works and buildings |
| `FLY ONCE`, `KEEP FLYING` | One flight, or a lasting route. A route is the default. |
| `LOAD FIRST`, `LOAD AFTER OTHERS` | A helicopter that loads first also gets a free pad first. The others leave its next load in the stock. |
| `STOCKS KEEP …` | How much always stays in the stock: 0, 100, 200 or 400. Every click takes the next value. |

- **It loads** at the own headquarters, storage depot, supply depot, logistics hub or helipad with the shortest way. It hovers 14 m above the ground for 6 seconds. With less than 24 to take it does not start.
- **It flies** 20 m/s with a load instead of 32 m/s. That gives air defence more time to fire. It cannot carry squads and a load together.
- **It sets the load down** in 3 seconds and does not land. Then it fetches the next one, or flies home for fuel and ammunition first.
- **Another order** ends the route. A load on the rope is not lost: it goes into the stock of the pad, or stands on the ground where the helicopter lands.

## Supply points

![A platoon around its supply point](evidence/air-supply/crates.jpg)

- **Range:** 45 m for ammunition, fuel and replacements, 60 m for field works and buildings. The words above it name what is left.
- **Up to four loads** within 40 m lie together. An empty point disappears.
- **Vehicles** drive around it like around a parked truck.
- **Enemies take it** when they stand alone within 15 m for 5 seconds. Units on foot and in vehicles can do that.
- **It can be destroyed.** It has 120 health. Units fire at it only when the player orders it, and what is inside is lost.
- A supply point also counts for the [front line](FrontLineMatches.md) in its own sector.

## When a route waits or ends

| Status | Reason |
| --- | --- |
| waits for stock | No stock has 24 more than it has to keep. |
| waits until the place is safe | Known enemies would take half of the helicopter's health there within 12 seconds. `LAND UNDER FIRE` overrules this. |
| air defence on the way, delivery ended | An air defence unit that the own side has seen in the last minute reaches the way and could shoot the helicopter down. |
| not enough fuel | A full tank is too small for the way there and back. |

Air defence that nobody has seen does not stop a route. Send a scout first.

When a helicopter is shot down, its load is lost with it.

## Numbers

A company of tanks, infantry fighting vehicles and squads holds a place 900 m away without any road. Every minute an attack comes. With two helicopters it still has at least 73% of its ammunition over ten minutes, without them 30%.

The amount of every material is exact while it is loaded, set down, captured, lost, saved and replayed. `AirSupplyTests` checks this.

The computer opponents bring loads to troops far from every depot: [Attacks from the air](SkirmishOpponent.md#attacks-from-the-air).

## Saves and replays

A delivery is part of a move command (`MoveShape.Transport` and `MoveShape.Load`). The settings are command kind 27.

The reference scenes `HelicopterLoad` and `HelicopterCrates` show the pictures above.
