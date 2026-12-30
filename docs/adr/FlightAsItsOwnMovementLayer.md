# Flight as its own movement layer

## Status

Accepted

## Context

All movement was movement on the ground, with routes, slopes, traffic and collision. Drones, helicopters and aircraft need none of that, but they need height, a turning circle, fuel by time and distance from each other.

## Decision

- Flight has its own system and its own components. `GroundMovementSystem` stays unchanged and has no exceptions for flying units.
- Both kinds of movement share the same orders. A flying unit carries the same `MovementOrder` and the same queue as a tank.
- One flight model covers hovering and forward flight. The minimum speed decides which one it is.
- Height is measured from one smooth surface that all units share. Looking ahead per unit was tried first. Fast and slow units then had different heights at the same place, and the layers no longer kept them apart.
- Units avoid each other by layers and only then to the side. They are handled one after another in a fixed order, slow climbers first, so the result does not depend on threads or on the order of creation in memory.
- The lowest flight is 40 m. Flying units therefore need no obstacle queries.
- Flying entries get their own mobility in the spatial index, so that every query for ground units skips them.
- The height command is a new command kind. The payload and state schemas stay as they are, because nothing that exists changes its meaning. A build without this kind rejects such a file with a clear message.

## Consequences

- A match without flying units pays only one count per tick, and its hashes stay the same.
- Avoidance is very reliable but not exact. See [Air movement](../AirMovement.md) for the numbers.
- Every pair of units is compared. That is cheap for 200 units. Far larger numbers would need the spatial index.
- The flight surface is built once from the terrain, which does not change during a match.
- Landing, detection and weapons follow on this basis.
