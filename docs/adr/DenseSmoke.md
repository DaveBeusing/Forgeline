# Dense smoke

## Status

Accepted. It changes the limits of the covered area in [Particles on the graphics card](ParticlesOnTheGraphicsCard.md).

## Context

Smoke is the most expensive effect when it fills the picture. A limit on the covered area dropped whole layers of particles, so smoke got thinner exactly in heavy fights, and it did so at Low before it did at Ultra. Everything was drawn at full resolution, although smoke has no fine detail.

## Decision

- **Large smoke is drawn at half resolution.** A puff goes there from a radius of 16 pixels, a picture of the explosion sheet from 32. Sparks, tracers, flashes, small flames, craters and small smoke stay at full resolution. The pass starts when large smoke would fill a quarter of the picture and ends below 15 %, because it costs a fixed amount itself.
- **It keeps the edges of houses and units.** Each pixel of the smoke stands for four pixels of the scene. In a chessboard pattern it takes the nearest or the farthest of their depths, so both sides of an edge find smoke that fits them. A pixel of the scene uses only those of its four neighbors that lie as deep as itself.
- **Nothing is dropped, it is thinned.** If soft particles would fill more than their limit, a smaller share of them is drawn. Each one then stands for several: it is up to a quarter larger and as dense in its middle as all of them together. Its edge gets only a little harder. The last particle is drawn in part, so the number can change without a jump. The share falls at once and grows back over about half a second.
- **Smoke that blocks sight is never left out,** and its puffs keep their size, because their edge shows where nobody sees through.
- **Limits.** Smoke and dust may fill one picture in addition to the limit of the other particles, which is half a picture at Low, one at Medium and two at High and Ultra. What they leave free, smoke may use. Half resolution counts a quarter, so one picture holds four layers. Only the part of a cloud inside the picture counts.
- **Order by blocks.** Effects are drawn from the back to the front, and the particles of one layer stay together. Small particles go before or after the large smoke, depending on what they stand behind.
- **Captures** that record evidence stay at full resolution.

A puff of a smoke screen took its colors from a picture that is smaller than itself. Beyond the picture they were undefined, which gave hard, blocky edges from close up. The puff now fades over to its own shading there.

## Order, measured

The same particles were drawn in blocks and sorted one by one, at 960 × 540 in software.

| Scene | Mean difference in levels | Mean strength of the smoke in levels |
| --- | ---: | ---: |
| 20 building explosions | 2.9 | 67.8 |
| 20 smoke screens | 4.3 | 20.8 |
| 10 of each, one through the other | 14.3 | 33.0 |

Sorting takes 0.6 ms of the processor for 4,096 particles, 2.3 ms for 16,384 and 9.5 ms for 65,536, and the particles exist only on the graphics card. Blocks look different where two kinds of clouds stand in the same place, but no block looks wrong, so they stay. This cloud goes in front of that one as a whole.

## Alternatives

- **Order-independent drawing:** weighted blending needs no sorting, but dark smoke in front of bright dust turns into a gray mixture. The order between effects is what makes an explosion readable.
- **Quarter resolution:** a sixteenth of the cost, but the edges of units would need a second pass at full resolution.
- **A lower limit of particles for Low:** that was the old way. A player at Low would see through smoke that hides units at Ultra.

## Consequences

- The amount of smoke over the scene differs by at most 10 % between Low and Ultra for a smoke screen, a building explosion and a camera among 20 smoke screens. For 20 building explosions at once it is at most 20 %. Tests hold these limits.
- Few dense puffs look smoother and rounder than many thin ones.
- The target needs 4.2 MB at 1,920 × 1,080. It lies in the memory of the shadow map, which is no longer needed at that time.
- Effects that stand very close to each other can still change their order when the camera moves around them.
- The time inside 20 clouds is an open measurement for the reference machine. The goal is 2.0 ms at Medium and 1,920 × 1,080.

## Pictures

- [A smoke screen before and after](../evidence/dense-smoke/wall-before-after.jpg)
- [Full resolution and half resolution at a house](../evidence/dense-smoke/full-and-half.jpg)
- [Among 20 smoke screens at Low and Ultra](../evidence/dense-smoke/inside-low-ultra.jpg)
- [20 building explosions at Low and Ultra](../evidence/dense-smoke/barrage-low-ultra.jpg)
