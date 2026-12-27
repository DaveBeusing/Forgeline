# The world stays in graphics memory

## Status

Accepted

## Context

The processor computed the place of every visible object between two ticks and sent all of them again in every frame, 112 bytes for each part and pass. Most objects are buildings and trees that never move.

## Decision

- Every object keeps a fixed place in one buffer on the graphics card. Its record holds the places of the previous and the current tick. A second buffer holds the parts of each object, such as hull, turret and wheels.
- Only changes are sent. A compute pass spreads them into the tables. An object that moves sends 36 bytes per tick, because the two places in its record take turns.
- The processor still chooses what is visible. Each view sends the list of its part numbers, and only the range that differs from the last frame.
- A second compute pass computes the place between the two ticks and the sway in the wind, and writes the same rows of 112 bytes as before. The shaders that draw objects, shadows and highlights are unchanged.
- Motion vectors come from the places that the graphics card computed for this and the last frame.
- Effects change completely with every tick. They are not stored and still send their rows.
- The tables follow the snapshot that the player's side may see. An object that leaves it is overwritten with zeros in the next frame. After a session change the tables start empty.
- Frames that are captured or recorded as evidence still compute the rows on the processor, so that a record holds every value the frame used. Devices without compute shaders do the same.

## Measurements

Live variant of `BattleTheatre`, 640 × 480, software rendering, mean upload per frame.

| | Before | After |
| --- | ---: | ---: |
| Objects | 148.4 KB | 18.7 KB |
| Decorations | 76.6 KB | 3.7 KB |
| Together | 225.0 KB | 22.4 KB |

A frame with a still camera and an unchanged tick sends nothing.

Pictures at 640 × 360, rows from the graphics card compared with rows from the processor:

| Scene | Different pixels |
| --- | ---: |
| `IndustrialBase` | 0 |
| `BattlefieldCombat` | 0 |
| `BattleTheatre` | 130 of 230,400. Three differ by more than 8 of 255 steps, at most by 28 |

The difference comes from rounding in the rotation between two ticks. The processor uses angle functions, the graphics card a polynomial.

## Consequences

- A frame costs a few more compute passes. What they cost on real graphics cards has to be measured.
- Captured reference pictures do not cover the tables. `WorldTableTests` compares the rows and the motion vectors of both ways instead.
- Detail levels and bounds of meshes stay on the processor until the graphics card chooses the visible objects. Nothing would read them there yet.
