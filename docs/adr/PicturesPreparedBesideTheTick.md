# Pictures prepared beside the tick

## Status

Accepted

## Context

The extractor ran as an observer inside the tick. Everything the picture needs was built while the simulation waited: instances, effects, alerts, sectors and the models of the interface. In a large battle this took more time than many systems of the simulation.

## Decision

- The work is split. Inside the tick a short capture copies the component storage, the combat events and the knowledge of the viewing side, and asks the services that change during a match. A thread of its own prepares the snapshot from this copy.
- The whole component storage is copied, about 1.4 MB in `BattleTheatre`. The copy keeps its arrays. Values are copied every time, the lists of owners only where an entity gained or lost a component. The code that builds the picture stays the same, and it cannot reach live components by mistake.
- There are two frames: one in preparation, one that waits. When the preparation falls behind, the waiting frame takes over the newest tick and keeps the events, cargo changes and sounds of the ticks between. There is no queue.
- What the viewing side saw is kept for every tick, so a shot counts as seen when it was seen in its own tick.
- Sectors and combat groups are prepared next to the instances when the machine has more than four processors. With four, one each stays free for the simulation, the renderer and the rest.
- The client learns the end of a match from the capture. The simulation stops with the same tick as before.
- A failure of the preparation is thrown on the simulation thread, like every other failure of a tick.

A list of components that the picture needs would make the copy smaller. A forgotten entry would silently show old or missing things, so everything is copied. Preparing the instances themselves in several parts was left out: the preparation already fits several times into one tick.

## Measurements

`BattleTheatre` on a virtual machine that is much slower than the reference computer, 200 ticks each.

| Median / p95 / p99 | Before | Now, inside the tick | Now, beside the tick |
| --- | ---: | ---: | ---: |
| At rest | 2.6 / 3.6 / 7.0 ms | 0.9 / 1.3 / 6.0 ms | 3.9 / 6.2 / 9.9 ms |
| In battle | 3.7 / 6.1 / 10.7 ms | 0.9 / 1.3 / 3.8 ms | 4.2 / 8.7 / 17.2 ms |
| At rest, two processors | | 0.7 / 0.8 / 0.9 ms | 2.3 / 3.4 / 7.5 ms |
| In battle, two processors | | 0.8 / 1.1 / 3.1 ms | 3.7 / 8.1 / 12.1 ms |

No tick was skipped in any run, so the picture was never older than one tick. The goal of 0.5 ms at p95 is not reached on this machine. It is to be measured on the reference computer.

## Consequences

- A snapshot arrives some milliseconds after its tick. Readers take the tick from the snapshot.
- Components may only refer to objects that never change. A test checks every component type of a match.
- When a target is destroyed during skipped ticks, the picture no longer knows what it was made of, so a hit can look like one on armor. A building whose destruction was skipped starts to fall in the next picture.
- Previews of long fortification lines, open overlays and debug views still do their work inside the tick, because they ask live services.
