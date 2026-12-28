# Smooth match start

## Status

Accepted

## Context

The first frames of a match took 0.4 to 0.7 seconds, and the cause was unknown. Meshes, textures and pipelines were already loaded at that point. The records of slow frames showed the time in the choice of visible objects, even with only nine of them in view, and it was gone a few frames later. The game was published without precompiled code: the runtime translated each method when it was first called, and the first frame calls the whole renderer.

## Decision

- The published client is precompiled (`PublishReadyToRun`). The runtime still optimizes code that runs often. Normal builds stay as they are, because precompiling takes time and helps only the player.
- Some methods cannot be precompiled, for example those that use the widest vector instructions of the processor. Buffers for each frame in flight are also created on first use. Therefore three complete frames of the match are drawn behind the loading screen. With software rendering it is one, because a frame takes very long there.
- The record of a slow frame now holds the number of translated methods and the time for it.

Calling every method once in a warm-up routine would need a list that nobody keeps up to date. A real frame always uses what a frame needs.

## Measurements

Published game in a virtual machine with software rendering, starts in alternating order. Processor time of the render thread without waiting for the graphics card.

| | Before | After |
| --- | ---: | ---: |
| First frame, behind the loading screen | 428, 501, 678 ms | 101, 106, 142 ms |
| Second frame | 40, 220, 276 ms | 19, 22, 22 ms, now hidden |
| First visible frame after that | 107, 128, 435 ms | 8, 7, 17 ms |
| Files of the published game without assets | 60 MB | 74 MB |

Loading until the first frame is several seconds shorter here. The software renderer takes seven seconds per frame in this setup, so the total loading time is to be measured on the reference computer.

The simulation gives the same result with and without precompiled code: 1,500 ticks of Central Divide write the same log and the same progression report, apart from the timings.

## Consequences

- The package is 14 MB larger, and publishing takes a little longer.
- Measurements of start and first frames need the published game, not a normal build.
- Whatever a match shows for the first time later on, such as a panel, may still be translated at that moment. The record of the slow frame shows it.
