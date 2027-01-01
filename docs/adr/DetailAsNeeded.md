# Detail of textures and models as needed

## Status

Accepted. It uses the [table of materials](MaterialTable.md) and the shared graphics memory, and gets the sizes on the screen from the choice of visible objects.

## Context

All textures and models of a match were loaded in full before the first picture. Memory therefore grew with every new landscape and every sharper texture. Fixed limits, 56 MiB for the compiled textures and 64 MiB in a scene, kept new content coarse.

## Decision

- A match begins with a coarse level of everything: textures with up to 64 texels on a side, and the simplest model in place of the finer ones. This part always stays, so nothing is ever missing and no placeholder is shown.
- Every picture reports how large its objects are on the screen. The processor knows this for what it draws. For the objects of the graphics card it visits up to 16,384 of them with every picture. Objects outside the picture count half, so that a turn of the camera finds them prepared.
- After everything was visited, and after eight pictures at the earliest, a plan gives every texture and model a level. A texture needs as many texels as its object can show. If the plan exceeds the budget, everything becomes one level coarser, until it fits. The ground always keeps its full detail.
- What is there already or on its way stays until something else needs the room. What was seen last goes last. While less than three quarters of the budget are in use, the rest is loaded before anybody asks for it. This is how units are ready before they leave their factory.
- A thread of its own reads the files. The render thread exchanges textures and models between two pictures, within the same limits for uploads as everything else and for at most one millisecond.
- The budget depends on the quality: 256, 512, 1,024 or 2,048 MB, but at most a third of the free graphics memory and at least 128 MB.
- What always stays grows with the content, so 192 MB on top of it are kept for detail, or a sixth of the free graphics memory if that is less. If the budget of the quality leaves less, it is exceeded. Otherwise the same levels push each other out again and again.
- The first picture behind the loading screen asks for everything that the start view needs. The loading screen waits for it for up to two seconds. During this time up to five more threads read, and only what the picture shows. One thread alone needed 1.2 s on a machine with four slow processors, three need 0.5 s. On a desktop computer with 24 processors, five starts needed 74 to 103 ms instead of 584 to 672 ms.
- Captures and fixtures load everything in full as before. Evidence never depends on what has arrived.
- The limit for the compiled textures is now 256 MiB, which the lowest quality still holds in full. In a scene, the budget of the quality applies.

## Alternatives

- **Feedback from the graphics card about the levels that it reads:** exact, but it needs another target and arrives some pictures later. The size on the screen is enough for objects. The ground will need its own answer.
- **Textures that are only partly in memory (tiled resources):** saves the exchange of whole textures, but the textures of this game are small, and a tile has 64 KB.
- **Not loading what is far away at all:** then something would be missing for a moment.

## Consequences

- The coarse part needs about 230 MB with the content of today. Most of it are the shared vertices of all models, which cannot leave one by one. At Low the limit is therefore about 430 MB instead of 268 MB.
- [Kept shadows](KeptShadows.md) show the coarser models until all models for the picture are there. Then they are renewed once.
- A file is read as a whole, also for a single level, because it is compressed and checked as a whole.
- With streaming, pools that save less than half of their vertices are taken apart if a coarser model can replace one of their meshes. Those meshes own their vertices and leave completely. The other shared vertex pools remain resident until the asset-store lease ends; the planner reserves each frozen pool once, including pools not yet uploaded. Streamed pooled meshes exchange only their private index buffers. Frozen CPU vertices and remapped indices also remain until store disposal so that reloaded meshes preserve the published pool layout; releasing decoded source meshes does not release that CPU cache.
- The requested-byte and one-millisecond upload limits govern scheduling between operations. They do not preempt a single GPU upload or synchronous filesystem read. Disposing joins the reader and discards queued results; its filesystem completion time is not a measured bounded latency. The 128 MB minimum can exceed a third of free memory on small adapters; planner reservations are not a physical VRAM measurement and exclude retired resources and staging still in flight.
- `AssetStreamingDiagnostics` reports budget, use, missing levels and how much coarser everything is because of the budget. The visual report of the client contains it as `assetStreaming`.
- `assetMegabytes` in the request of `BattleTheatreLiveRun` sets another budget. Zero loads everything in full.

## Measurements

One second of the large battle with 1,000 units on a software adapter, 320 x 240, camera on its tour, budget 512 MB, one run each:

| | As needed | Everything in full |
| --- | ---: | ---: |
| Start view complete after | 0.18 and 0.26 s | - |
| Frame, median / 95th percentile | 924 / 1,206 ms | 995 / 1,190 ms |
| Textures and models at the start of the battle | 136 MB | not measured |
| After one second, with everything loaded in advance | 167 MB | not measured |

How often levels are exchanged at Low, on a software adapter without drawing the picture. The camera flies twice over the five fronts of the large battle. What always stayed needed 187 MB there, and the busiest picture 101 MB of detail:

| Room for detail | Loaded in the first round | Loaded in the second round |
| ---: | ---: | ---: |
| 81 MB, as before | 1,519 | 985 |
| 148 MB | 871 | 183 |
| 201 MB, as now | 965 | 0 |

In the measurement of one second, 200 textures and models were exchanged. A software adapter says nothing about the frame times of a graphics card. Whether every frame stays within 4 ms of the median still has to be measured there.
