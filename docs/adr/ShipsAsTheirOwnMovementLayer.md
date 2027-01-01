# Ships as their own movement layer

## Status

Accepted

## Context

Water was only an obstacle. Ships need depth, width and room to turn, they stop slowly and cannot turn on the spot. Neither the movement on the ground nor flight covers that.

## Decision

- Ships have their own system and their own components, like [flight](FlightAsItsOwnMovementLayer.md). The other two systems stay unchanged.
- All units share the same orders. A ship carries the same `MovementOrder` and the same queue as a tank.
- The water map is derived from the rivers and waters that a map already has. Map files and their checksums stay as they are.
- Every size of ship has its own layer with a precise distance to the shore, because a boat and a frigate share hardly any way.
- Ships avoid each other by looking ahead along real curves. They are handled one after another in a fixed order, so the result does not depend on threads.
- The distance between hulls is a hard limit. A ship rather stops than touches another one.
- The height below a bridge is one number for all bridges. The maps do not know the real height of a deck.

## Consequences

- A match without ships pays one count per tick, and its hashes stay the same.
- Ships in a crowd sometimes wait or go astern. They never overlap.
- Every pair of ships is compared. That is cheap for 100 ships.
- Water that exists only in the picture, as on Central Divide, carries no ships.
- Real units, weapons and harbours follow on this basis.
