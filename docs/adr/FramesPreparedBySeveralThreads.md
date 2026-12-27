# Frames prepared by several threads

## Status

Accepted

## Context

The render thread selected every visible object alone: position between two ticks, visibility for the camera and all shadow views, level of detail, mesh, material and moving parts. With 10,000 visible objects and shadows this took about 7 ms, four fifths of it in the selection. A picture at 144 Hz has less time than that for everything.

## Decision

- The objects are divided into blocks of 256, which is also the page of the prepared objects. A block writes only into lists of its own. The render thread joins the blocks in their order. The size of the blocks never depends on the machine, so the lists are the same with any number of threads.
- The instances are written straight into the upload buffer. Every block gets its own places in it beforehand. The memory is written in whole instances and never read, because reading it is very slow. While a capture records its input, the way over ordinary memory is used.
- The threads belong to a `WorkerTeam` of their own and not to the `JobScheduler`. A tick occupies the scheduler for a long time, and a picture must not wait for it. The render thread works too, so it never waits for a thread that has not woken up.
- Three processors stay free: one for the render thread, one for the tick and one for the snapshot beside it. There are at most eight threads including the render thread. With three processors or fewer, and with fewer than 1,024 candidates, the render thread does everything itself.
- Only the render thread loads meshes and materials. A block that finds an unknown name reports it and runs again after the render thread has looked it up. This happens in the first picture that shows something new.
- The limits for effects count over all blocks. A block assumes that it is the first one. Only when a limit is reached, the affected blocks run again with the right start.
- The shadow budget keeps its order. It sorts only the part of the list that it reaches.

Letting threads write into a shared list with a counter would save the joining. The order would then change from picture to picture, and with it which of two surfaces at the same depth wins.

## Measurements

10,000 visible objects with shadow maps, on a virtual machine with four processors that is much slower than the reference computer. Median / p95 on the render thread.

| Threads | Whole frame |
| --- | ---: |
| Before | 6.8 / 9.0 ms |
| 1 | 6.3 / 6.7 ms |
| 4 | 3.3 / 4.2 ms |

These are runs of 150 to 300 frames. The longer measurement with `--frame-workers`, 1,024 frames, gives 6.2 / 12.1 ms with one thread, 3.8 / 5.4 ms with four and 3.9 / 6.3 ms with eight threads on these four processors. The machine is shared, so its p95 varies a lot.

About 0.95 ms of this stays on the render thread with any number of threads. The goal of 2 ms at p95 with eight threads is to be measured on the reference computer, because this machine has only four processors.

`BattleTheatre` in battle, ticks beside pictures at the same time, 70 ticks per run, two and three runs. One helper, as chosen for four processors.

| | Tick, mean of p95 | Preparation of a picture, median |
| --- | ---: | ---: |
| Without helper | 927 ms | 26.6 ms |
| With helper | 937 ms | 18.4 ms |

The runs of the same kind differ by up to 8 %, so the difference of 1 % says only that no large cost is visible here.

## Consequences

- Code that a block runs must not change anything shared. New properties of an object are selected in `SelectionBlock`, new resources are looked up in the render thread.
- A test draws the same battle with 1, 4, 8 and 24 threads and compares every draw call and every byte.
- The live variant of `BattleTheatre` can run ticks beside pictures and set the number of helpers.
