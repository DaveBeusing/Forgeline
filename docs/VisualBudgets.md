# Visual budgets and reference battles

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

Three frozen battles and one large battle show how a crowded battlefield looks and what it costs. Every change of the picture is compared and measured with them, under the same conditions.

## The battles

The three frozen battles stand on the settled Central Divide map, so houses, streets, fields, trees and ground detail are the ones of a match. Both sides have equal numbers and face each other across a front in the middle of the picture. Nobody shoots while the picture is set up; muzzle flashes and explosions are placed effects.

| Scene | Place | Squads | Vehicles | Effects | Also |
| --- | --- | ---: | ---: | ---: | --- |
| `BattleVillage` | a village with yards | 24 | 8 | 18 | 4 wrecks, craters and scorch marks |
| `BattleOpenField` | fields with tree lines | 10 | 22 | 16 | 10 trenches, 6 wrecks, more craters |
| `BattleStress` | a town | 200 | 80 | 60 | 12 wrecks |

Half of the effects are smoke and fire that keep burning, the other half have just started. The seeds are fixed. The camera looks at the same point from 40, 120, 420 and 1,000 m. The [land around the map](Graphics.md#landscape-beyond-the-border) is drawn as in a match, because the border is in sight from 1,000 m.

`BattleReferenceSceneTests` checks these numbers and that the same battle is built every time. A change of a battle needs a new `Version` in `BattleReferenceScene`, new pictures and a new baseline below. Version 2 added the land around the map; the numbers below are from version 1.

## Render all pictures

Build the committed revision and the runtime assets first, then run one command:

```powershell
pwsh ./build/Invoke-RtsReferenceQualification.ps1 -Battle -OutputRoot artifacts/battle
```

It renders the three battles at all four distances in 1920 x 1080 with Medium quality. Every picture is rendered twice and the run fails if a single pixel differs. `contact-sheet.html` in the output folder shows all pictures side by side with their GPU time.

- All daylight presets: add `-Daylights ClearDay,Overcast,Dusk,Night`.
- The other climates: add `-Climates Temperate,Autumn,Winter,Desert`, see [Pictures of every climate](#pictures-of-every-climate).
- Other settings: `-Scenes`, `-Profiles`, `-Displays`, `-Samples` and the graphics options work as with `-Capture`.
- Compare with an earlier run: add `-BaselineRoot` with its output folder.
- Render every picture even if some differ between their renderings: add `-ContinueAfterMismatch`. The contact sheet marks those pictures, and the run fails at the very end. A part with such a picture is not compared with an earlier run.
- Without a graphics card: add `-Software -Displays 640x360`. These pictures show the content, but give no timing.

See [Native visual reference evidence](VisualReferenceEvidence.md) for what a capture records.

### Pictures of every climate

One command renders the battles in all daylights and a small set for each of the other climates:

```powershell
pwsh ./build/Invoke-RtsReferenceQualification.ps1 -Battle -Daylights ClearDay,Overcast,Dusk,Night -Climates Temperate,Autumn,Winter,Desert -OutputRoot artifacts/climates
```

Each of autumn, winter and desert adds twelve pictures: `MapForest`, `MapFields` (yards in the desert) and `MapRiver` from 120 and 420 m, on a clear day and in the daylight that changes the climate most. That is overcast with rain in autumn, night in winter and dusk in the desert. `-Daylights` only chooses the daylights of the battles. Without `-Climates` the run renders the temperate battles alone, and their names and fingerprints are the same in both cases.

The parts are called `Winter-Night` and the like. The manifest names the climate in `climate`, the contact sheet names it in the row, and `-BaselineRoot` compares these pictures like all others.

All 36 additional pictures together take 8 minutes and 47 seconds on the reference machine. Their frame times with commit `2807b018`, 1920 x 1080 and Medium, as p50 / p95 in milliseconds:

| Picture | CPU, 120 m | GPU, 120 m | CPU, 420 m | GPU, 420 m |
| --- | ---: | ---: | ---: | ---: |
| Autumn, clear day, forest | 3.51 / 10.38 | 3.48 / 3.87 | 2.40 / 3.94 | 2.35 / 3.65 |
| Autumn, clear day, fields | 3.10 / 5.91 | 3.07 / 4.17 | 2.35 / 4.20 | 2.33 / 2.63 |
| Autumn, clear day, river | 1.88 / 3.47 | 1.82 / 3.02 | 2.24 / 4.23 | 2.19 / 4.25 |
| Autumn, overcast, forest | 3.52 / 10.42 | 3.52 / 4.81 | 2.31 / 3.70 | 2.26 / 3.55 |
| Autumn, overcast, fields | 3.04 / 4.33 | 2.98 / 4.21 | 2.27 / 4.00 | 2.24 / 2.61 |
| Autumn, overcast, river | 1.73 / 3.16 | 1.72 / 2.96 | 2.04 / 5.24 | 2.05 / 3.21 |
| Winter, clear day, forest | 3.38 / 5.15 | 3.38 / 3.74 | 2.37 / 5.21 | 2.26 / 4.39 |
| Winter, clear day, fields | 2.91 / 4.21 | 2.89 / 3.25 | 2.24 / 4.43 | 2.20 / 3.31 |
| Winter, clear day, river | 1.73 / 4.48 | 1.71 / 3.09 | 2.28 / 5.57 | 2.12 / 4.63 |
| Winter, night, forest | 3.52 / 12.04 | 3.50 / 4.49 | 2.29 / 4.58 | 2.24 / 3.36 |
| Winter, night, fields | 2.92 / 5.95 | 2.87 / 4.18 | 2.16 / 4.46 | 2.20 / 2.56 |
| Winter, night, river | 1.67 / 4.68 | 1.68 / 3.23 | 2.11 / 4.17 | 2.07 / 3.40 |
| Desert, clear day, scrub | 2.38 / 13.56 | 1.50 / 3.91 | 1.59 / 3.63 | 1.41 / 2.60 |
| Desert, clear day, yards | 1.80 / 5.02 | 1.61 / 4.02 | 1.45 / 3.87 | 1.40 / 2.32 |
| Desert, clear day, river | 1.50 / 4.67 | 1.46 / 2.86 | 2.61 / 4.38 | 2.70 / 3.81 |
| Desert, dusk, scrub | 1.59 / 14.83 | 1.33 / 1.66 | 2.02 / 5.22 | 1.43 / 2.72 |
| Desert, dusk, yards | 1.48 / 4.10 | 1.53 / 2.68 | 2.20 / 3.88 | 2.29 / 3.34 |
| Desert, dusk, river | 1.88 / 4.51 | 1.55 / 3.71 | 2.43 / 4.97 | 1.86 / 3.73 |

Somebody worked on the machine during this run, so the p95 values are upper bounds.

## The large battle

`BattleTheatre` shows what the largest map costs. It stands on a generated map of 4,096 x 4,096 m with fixed seed 585, and five fronts are fought on it at the same time.

| What | Per front | On the whole map |
| --- | ---: | ---: |
| Squads | 120 | 600 |
| Vehicles | 80 | 400 |
| Units, half of them on each side | 200 | 1,000 |
| Buildings and belts | 300 | 1,500 |
| Effects, half of them smoke and fire that keep burning | 60 | 300 |

The industry belongs to the player, so all of it is visible, and it stands without producing. Every opposing unit is shown where it was last seen or where it stands, so the picture always contains both armies. `BattleTheatreTests` checks these numbers and that the same battle is built every time.

```powershell
pwsh ./build/Invoke-RtsReferenceQualification.ps1 -Battle -Theatre -OutputRoot artifacts/theatre
```

One command makes four recordings:

- `bookmarks`: a front from 120, 420 and 1,000 m. Every picture is rendered twice and must not differ in a single pixel.
- `map`: the whole map in one picture, also rendered twice.
- `tour`: a camera path of 60 seconds that visits every front at 120 m and rises once to the whole map. It writes the times of 3,600 frames. `-Samples` changes that number. The flight draws like a match: with the same helper threads, kept shadows and objects that the graphics card chooses. `renderThread` in the manifest says how long the render thread prepares the ground, prepares the objects, records and waits, and lists the 32 slowest frames.
- `live.json`: the same armies fight. `-LiveSeconds` sets the length, 60 seconds by default. The report has p50, p95 and p99 of the simulation tick, the part of it that belongs to the picture, the preparation beside the tick, the age of the shown picture in ticks, the frame on the processor including the wait for the graphics card, the graphics time and the managed allocations.

A match of full length is measured on its own:

```powershell
pwsh ./build/Invoke-RtsReferenceQualification.ps1 -Battle -Theatre -LongMatch -Profiles Low,Medium,High -OutputRoot artifacts/long-match
```

Two armies of 200 units each fight for 30 minutes of match time, on the same map and with the same industry. The five fronts fight in turns of one minute, and after each turn a new unit replaces each fallen one, so the load stays until the end. Ticks and pictures run side by side as in a match. The report for each quality, such as `match-Medium.json`, also names the ten slowest pictures and ticks with their time.

`-AirUnitsPerSide 40` adds the sky to every live battle: gunships, fighters, ground-attack aircraft, transport helicopters and recon drones. A part of each army on the ground is then flak, air-defence teams and launchers, jammers and drone teams. Pictures of the frozen battle stay the same. This is the run for the whole army:

```powershell
pwsh ./build/Invoke-RtsReferenceQualification.ps1 -Battle -Theatre -LongMatch -AirUnitsPerSide 40 -Profiles Low,Medium,High -OutputRoot artifacts/long-match-air
```

Three switches measure the live battle alone, without pictures of it. They can be combined:

```powershell
pwsh ./build/Invoke-RtsReferenceQualification.ps1 -Battle -Theatre -LargestMap -OutputRoot artifacts/largest-map
pwsh ./build/Invoke-RtsReferenceQualification.ps1 -Battle -Theatre -Battles 10 -OutputRoot artifacts/ten-battles
pwsh ./build/Invoke-RtsReferenceQualification.ps1 -Battle -Theatre -DebugLayer -LiveSeconds 10 -OutputRoot artifacts/debug-layer
```

- `-LargestMap` takes a map of 8,192 x 8,192 m with twenty fronts and 500 units on each side. The camera needs 240 seconds for its round.
- `-Battles` fights several battles in one window, each on a fresh map with fresh renderers. `memoryAfterBattles` in the report has the memory that is left after each one. All other values belong to the last battle.
- `-DebugLayer` lets Direct3D check every call and fails at the first error. It needs the optional Windows feature "Graphics Tools", and its times are of no use.

`-ResolutionScale` draws the world smaller and enlarges it, also in the live battle. The live run computes one tick and then three frames on the same thread. It shows what each part costs, not how smooth the picture is in a match, where the simulation has its own thread.

### Targets

On the reference machine, 95th percentile unless stated otherwise:

| Value | Target | Measured |
| --- | ---: | --- |
| Frame interval, Medium at 1080p | 16.7 ms, p99 20 ms | 15.6 ms, p99 23.6 ms |
| Render thread, including the wait for the graphics card | 4 ms | 5.3 ms |
| Graphics time | 11 ms | 3.9 ms |
| Simulation tick | p99 40 ms | 51 ms, median 6.8 ms |
| Longest frame after the first one | 50 ms | 57.5 ms, three frames of 3,600 above 50 ms |
| Video memory at Medium | 3 GB | 1.2 GB |

Measured on build 732f2ff5 with driver 32.0.15.9653, on mains power, in one run each. The frame interval, graphics time, longest frame and memory come from the camera path, the other rows from the live battle of 120 seconds. That battle starts with 500 units on each side. After 120 seconds 173 units are left.

| Camera path at 1080p | Low | Medium | High |
| --- | ---: | ---: | ---: |
| Frame interval, p95 / p99 | 10.5 / 17.0 ms | 15.6 / 23.6 ms | 14.4 / 20.9 ms |
| Longest frame | 39.5 ms | 57.5 ms | 46.0 ms |
| Graphics time, p95 / p99 | 2.1 / 2.9 ms | 3.9 / 4.0 ms | 4.5 / 4.7 ms |
| Tick of the live battle, p95 / p99 | 16.6 / 34.7 ms | 21.1 / 51.2 ms | 22.4 / 47.3 ms |
| Extraction inside the tick, p95 / p99 | 0.9 / 3.6 ms | 1.2 / 3.9 ms | 1.1 / 5.0 ms |
| Video memory | 0.9 GB | 1.2 GB | 1.2 GB |
| Memory of the whole process | 1.9 GB | 1.7 GB | 2.7 GB |

- **The graphics card is never the limit.** It needs less than 6 ms in every single frame. The slow frames wait for the processor.
- **The tick is short most of the time and has rare peaks.** Its median is 7 ms, but one tick in a hundred takes more than 50 ms.
- The remaining targets for this battle are collected in [#623](https://github.com/davebeusing/forgeline/issues/623).

### The same battle on a desktop computer

Medium at 1920 x 1080, 95th percentile unless stated otherwise. Measured at commit `2c1023b5` on a desktop computer with an NVIDIA GeForce RTX 5070 (12 GB), an Intel Core Ultra 9 285K and 128 GB of memory, power plan "Balanced":

| Value | Target | Measured |
| --- | ---: | --- |
| Time per frame without vertical sync, camera path | 16.7 ms, p99 20 ms | 8.4 ms, p99 12.2 ms |
| Render thread without waiting for the graphics card | 4 ms | 2.9 to 3.1 ms at commit `9bd92937`, 8.3 ms before |
| Graphics time | 11 ms | 4.9 ms |
| Simulation tick alone | p99 40 ms | p99 32.1 ms |
| Simulation tick beside the pictures, as in a match | p99 40 ms | p99 35.2 to 37.6 ms at commit `d33dd2ed`, 40.7 to 44.6 ms before |
| Extraction | 1.5 ms | 1.0 ms |
| Part of the extraction inside the tick | 0.5 ms | 0.35 to 0.39 ms over the whole minute at commit `13703acb`, 0.75 to 0.82 ms at `d33dd2ed`, 1.0 ms before |
| Shadows | 2 ms | 1.7 ms |
| First view complete | 500 ms | 74 to 103 ms at commit `b7282623`, 584 to 672 ms before |
| Longest frame of the camera path | 50 ms | 18.7 ms |
| Video memory at Medium | 3 GB | 1.2 GB |

The same camera path, 3,600 frames in each level, in milliseconds:

| Level | Frame p50 / p95 / p99 / longest | Render thread p50 / p95 / p99 | Graphics p50 / p95 / p99 | Video memory |
| --- | --- | --- | --- | ---: |
| Low, 1920 x 1080 | 2.9 / 6.1 / 10.5 / 17.8 | 2.9 / 6.1 / 10.5 | 1.7 / 2.1 / 2.2 | 993 MB |
| Medium, 1920 x 1080 | 4.3 / 8.4 / 12.2 / 18.7 | 4.1 / 8.3 / 12.2 | 3.3 / 4.9 / 5.5 | 1,230 MB |
| High, 2560 x 1440 | 5.9 / 9.4 / 13.1 / 29.2 | 4.3 / 9.0 / 12.4 | 5.3 / 7.5 / 8.2 | 1,340 MB |
| Ultra, 1920 x 1080 | 5.4 / 10.8 / 14.5 / 33.6 | 4.6 / 10.5 / 13.5 | 4.5 / 6.4 / 7.1 | 1,421 MB |

That camera path prepared every frame on one thread, chose every object twice and never reused shadows. A match does none of that. Since [#860](https://github.com/davebeusing/forgeline/issues/860) the path works like a match, with seven helpers. Measured at commit `9bd92937` on the same computer, in milliseconds:

| Level | Render thread p50 / p95 / p99 | Frames above 4 ms | Graphics p50 / p95 / p99 |
| --- | --- | ---: | --- |
| Medium, 1920 x 1080, first run | 2.2 / 3.1 / 4.3 | 47 of 3,600 | 3.6 / 5.2 / 5.7 |
| Medium, 1920 x 1080, second run | 2.2 / 2.9 / 3.7 | 26 of 3,600 | 3.6 / 5.3 / 5.8 |
| High, 2560 x 1440 | 2.4 / 3.1 / 4.1 | 41 of 3,600 | 5.6 / 8.0 / 8.5 |

The render thread therefore keeps its 4 ms. The slowest frames are among the first 35, with 14 to 20 ms. After them no frame needs more than 12 ms, and the three that return in every run prepare the ground for 6 to 8 ms.

Since [#861](https://github.com/davebeusing/forgeline/issues/861) the simulation shares more of its work. Two live runs of 60 seconds with three variants each, at commit `d33dd2ed` on the same computer, in milliseconds:

| Value | p50 | p95 | p99 |
| --- | ---: | ---: | ---: |
| Part of the extraction inside the tick, whole minute | 0.20 to 0.22 | 0.75 to 0.82 | 5.1 to 6.1 |
| The same after the first ten seconds | 0.18 to 0.19 | 0.45 to 0.47 | 0.57 to 0.60 |
| Simulation tick, whole minute | 4.8 to 4.9 | 11.7 to 14.1 | 35.2 to 37.6 |
| The same after the first ten seconds | 4.7 | 6.5 to 7.4 | 8.2 to 9.8 |

In the first seconds all code runs for the first time and both sides are complete, so the slowest ticks are there: two ticks of 104 to 163 ms within the first half second. The values after ten seconds also have a smaller battle, because many units are already lost.

Most of the remaining time came from the soldiers: every shot posed the whole soldier to find the muzzle. The muzzles are now known in advance. Two runs at commit `13703acb`, in milliseconds:

| Value | p50 | p95 | p99 |
| --- | ---: | ---: | ---: |
| Part of the extraction inside the tick, whole minute | 0.14 to 0.17 | 0.35 to 0.39 | 0.9 to 1.9 |
| Simulation tick, whole minute | 4.7 to 4.9 | 11.7 to 13.9 | 34.7 to 38.9 |
| The same after the first ten seconds | | 6.7 to 7.4 | 8.1 to 9.4 |

The camera path at the same commit, 3,600 frames, in milliseconds:

| Level | Frame p50 / p95 / p99 / longest | Render thread p50 / p95 / p99 | Graphics p50 / p95 / p99 | Shadows p50 / p95 / p99 |
| --- | --- | --- | --- | --- |
| Medium, 1920 x 1080 | 3.7 / 5.4 / 6.0 / 19.8 | 2.2 / 3.0 / 3.7 | 3.7 / 5.3 / 5.8 | 1.2 / 1.9 / 2.2 |
| High, 2560 x 1440, drawn at 0.67 and scaled up | 4.5 / 6.4 / 7.2 / 20.8 | 2.6 / 3.5 / 4.5 | 4.5 / 6.3 / 6.8 | 1.3 / 2.0 / 2.2 |

Ten battles in a row in the same window end with the same video memory of 998 MB and the same 33 resources after each one. The managed memory grows from 37.4 to 38.3 MB. A run with the debug layer reports no warning and no error.

#### On the largest map

A map of 8,192 m with twenty fronts, 500 units per side and 6,000 parts of industry, live for 240 seconds on the same computer. The conveyors built their whole network anew in every tick until commit `13703acb`, and keep it since commit `5e57c547`. In milliseconds, p50 / p95 / p99:

| Value | Target | Medium, 1920 x 1080 | High, 2560 x 1440, drawn at 0.67 and scaled up |
| --- | ---: | ---: | ---: |
| Frame | p95 16.7, p99 20 | 2.9 / 5.5 / 9.3 | 3.4 / 5.7 / 9.7 |
| Frame before the change | | 2.5 / 15.3 / 18.2 | 2.6 / 15.6 / 18.6 |
| Graphics | p95 11 | 3.0 / 4.0 / 4.4 | 3.4 / 4.2 / 4.6 |
| Shadows on the graphics card | p95 2 | 1.2 / 1.9 / 2.3 | 1.3 / 1.9 / 2.2 |
| Simulation tick | p99 40 | 4.2 / 8.3 / 22.2 | 4.1 / 8.2 / 21.4 |
| Simulation tick before the change | | 21.4 / 45.0 / **77.6** | 21.7 / 47.0 / **76.5** |
| Part of the extraction inside the tick | p95 0.5 | 0.29 / 0.44 / 1.04 | 0.29 / 0.43 / 1.03 |
| First view complete | 500 | 96 | 106 |
| Longest frame | 50 | 35.4 | **71.3** |
| Video memory | 3 GB at Medium | 1.3 GB | 1.8 GB |

The frame of 71.3 ms came after 100 seconds, beside no long tick and no long extraction. It did not come back: two more runs of High at commit `adcdf28e` have no frame above 32.5 ms and the same values otherwise. Windows logged nothing at that time, so the cause is not known.

#### Graphics time of every part

The camera path of the theatre, 3,600 frames in each level at commit `bb560043`, in milliseconds, p50 / p95:

| Part | Low, 1080p | Medium, 1080p | High, 1440p | High, 1440p from 0.67 | Ultra, 1080p |
| --- | ---: | ---: | ---: | ---: | ---: |
| Shadows of the ground | 0.02 / 0.03 | 0.18 / 0.69 | 0.22 / 0.75 | 0.21 / 0.74 | 0.45 / 0.97 |
| Shadows of objects | 0.06 / 0.19 | 0.19 / 0.43 | 0.23 / 0.58 | 0.23 / 0.53 | 0.25 / 0.83 |
| Shadows of plants, with the choice of all plants | 0.09 / 0.11 | 0.13 / 0.24 | 0.14 / 0.32 | 0.14 / 0.33 | 0.17 / 0.45 |
| Ground and water | 0.36 / 0.55 | 0.96 / 1.52 | 1.73 / 2.72 | 0.85 / 1.47 | 1.03 / 1.64 |
| Plants | 0.15 / 0.31 | 0.41 / 1.00 | 0.67 / 1.66 | 0.48 / 1.11 | 0.84 / 1.52 |
| Objects | 0.19 / 0.39 | 0.34 / 1.06 | 0.38 / 1.43 | 0.33 / 0.91 | 0.35 / 1.05 |
| Particles | 0.01 / 0.07 | 0.03 / 0.17 | 0.04 / 0.29 | 0.04 / 0.29 | 0.04 / 0.18 |
| Composition, air and finishing | 0.03 / 0.03 | 0.30 / 0.32 | 0.57 / 0.74 | 0.55 / 0.70 | 0.46 / 0.48 |
| Ambient occlusion | 0.00 / 0.00 | 0.08 / 0.08 | 0.22 / 0.31 | 0.10 / 0.14 | 0.21 / 0.26 |
| Smoothing over time | 0.00 / 0.00 | 0.00 / 0.00 | 0.00 / 0.00 | 0.46 / 0.73 | 0.19 / 0.22 |
| Interface | 0.02 / 0.02 | 0.02 / 0.02 | 0.02 / 0.02 | 0.02 / 0.02 | 0.02 / 0.02 |
| Everything else | 0.04 / 0.05 | 0.06 / 0.13 | 0.07 / 0.14 | 0.05 / 0.12 | 0.05 / 0.12 |
| **Whole frame** | 1.02 / 1.37 | 2.89 / 4.55 | 4.84 / 7.18 | 3.72 / 5.66 | 4.32 / 6.12 |
| Whole frame at commit `adcdf28e` | 1.76 / 2.42 | 3.52 / 5.01 | 5.34 / 7.59 | 4.48 / 6.24 | 5.10 / 6.87 |

At commit `adcdf28e` one step of the choice of plants ran on a single thread of the graphics card and took about 0.75 ms in every picture of every level. It now runs on 256 threads. Low needs 35 % of the graphics time of Medium, with a limit of 40 %.

`BattleStress` with a fixed camera 120 m away takes 7.0 / 7.9 ms in High at 1440p and 5.0 / 6.0 ms from 0.67. Its particles take 0.4 ms. Drawing smaller and scaling up therefore needs 71 % of the native time, and not the 65 % that [#619](https://github.com/davebeusing/forgeline/issues/619) hoped for: shadows, the choice of the objects and the smoothing cost the same at every size. The frame stays far below its budget either way.

#### Start and largest map

Measured at commit `bb560043` with the published game:

- The menu is there after 1.0 to 1.1 seconds. A match on Central Divide loads in 11.1 seconds without and in 9.3 to 9.7 seconds with stored pipelines. Its first frame takes 0.3 instead of 0.7 seconds, and no later frame in 45 seconds takes more than 34 ms.
- A map of 8,192 m with towns is generated in 4.2 to 5.7 seconds, with a target of 60 seconds. A run that starts the game, generates this map, loads it, draws and closes takes 16.8 seconds, so loading alone stays below its target of 15 seconds.
- With vertical sync at 60 Hz a frame comes every 16.7 ms, in a window and without a border. Its deviation is 1.0 to 1.2 ms (p95), and a command reaches the output after 16.7 to 19.5 ms (p95). [#932](https://github.com/davebeusing/forgeline/issues/932) looks into the deviation.

All 32 pictures of the reference battles were looked at in Medium and High. None lacks a texture or flickers between its two renderings, but 3 pairs differ by a few values that nobody can see. What looked wrong became [#928](https://github.com/davebeusing/forgeline/issues/928), [#929](https://github.com/davebeusing/forgeline/issues/929), [#930](https://github.com/davebeusing/forgeline/issues/930) and [#931](https://github.com/davebeusing/forgeline/issues/931). The bright discs of explosions are [#866](https://github.com/davebeusing/forgeline/issues/866).

What these values do not say:

- The time per frame is measured without vertical sync. It is not the interval between two pictures on a screen.
- In the live run the number of units falls from 1,000 to 182 within 60 seconds, so its load falls too.
- Somebody used the computer during the first run in Ultra. A second run confirmed its values, and those of Low.
- Five pictures in Medium differed slightly between their two renderings, so those runs count as failed although their times are complete. [#841](https://github.com/davebeusing/forgeline/issues/841) works on it.
- An HDR display, cards of AMD and Intel, smaller processors and movement judged by eye are still open in [#933](https://github.com/davebeusing/forgeline/issues/933).

### A match of 30 minutes

Two armies of 200 units each fight for 30 minutes of match time at 1920 x 1080. Measured at commit `20a1c374` on the reference machine. Low ran once, Medium and High twice:

| Long match | Target | Low | Medium, 1st / 2nd run | High, 1st / 2nd run |
| --- | ---: | ---: | ---: | ---: |
| Frame, p50 | | 1.7 ms | 2.6 / 2.6 ms | 2.8 / 2.8 ms |
| Frame, p95 | 16.7 ms | 4.0 ms | 6.1 / 5.9 ms | 6.7 / 6.6 ms |
| Frame, p99 | 25 ms | 16.0 ms | 20.7 / 19.4 ms | 21.8 / 20.9 ms |
| Longest frame after the first second | 100 ms | 85 ms | **2,339** / 82 ms | **2,035** / 75 ms |
| Finer levels loaded | 2,000 at Low | 1,002 | 936 / 914 | 1,779 / 1,779 |
| Finer levels dropped | | 206 | 111 / 101 | 0 / 0 |
| Full garbage collections | | 98 | 49 / 61 | 68 / 68 |
| Textures and meshes, in use / allowed | | 426 / 426 MiB | 512 / 512 MiB | 708 / 1,024 MiB |

- **Low no longer loads all the time.** The coarse levels that always stay need about 230 MB, and its budget now leaves room above them. Before [#853](https://github.com/davebeusing/forgeline/issues/853), at build ed118de8, it loaded 41,459 finer levels and its longest frame took 324 ms.
- **All targets are met, except for one frame of over two seconds in each first run of Medium and High.** The PC was used during these runs. The repeated runs did not show such a frame, and its cause is unknown.
- **Starting other programs was slow near the end of the match on High,** 5 to 9 seconds instead of 0.1, while processor and disk had little to do. It went away when the match ended. Nobody has looked into it yet.
- **What the run leaves out.** A frame is the time that the render thread needs for one picture, including the wait for the graphics card. The run draws three pictures for each tick without waiting for a clock, so the 30 minutes pass in about 10. There is no HUD and no computer opponent. Video memory of the game alone was not recorded.

### The same with 40 units in the air on each side

Not yet measured on the reference machine. The ticks alone were measured on a cloud machine with 4 cores and without pictures, 200 units on the ground and 40 in the air on each side:

| Ticks | Target | One front at a time, as in the long match | All fronts at once |
| --- | ---: | ---: | ---: |
| p50 | | 5.3 ms | 3.2 ms |
| p95 | | 23.6 ms | 24.7 ms |
| p99 | 50 ms | 40.1 ms | 63.1 ms |

The slow ticks are the first ones after all units got their orders. The test `ABattleInTheAirKeepsItsStrengthToo` writes the first column again when `FORGELINE_AIR_BATTLE` names a file.

## Budget

GPU time in `BattleVillage`, 1920 x 1080, Medium, 95th percentile, on the reference machine (NVIDIA RTX PRO 5000 Blackwell Laptop):

| Pass | Budget | Measured, 120 m |
| --- | ---: | ---: |
| Shadows | 2.0 ms | plants 1.35 ms, ground 0.12 ms, units and buildings 0.12 ms |
| Ambient occlusion | 1.0 ms | 0.07 ms |
| Anti-aliasing | 0.8 ms | spatial: part of the composition, which takes 0.5 ms; temporal: 0.13 ms more |
| Vegetation | 2.0 ms | 0.6 ms with ground cover |
| Terrain and water | 1.5 ms | 0.8 ms |
| Units and buildings | 2.0 ms | 0.4 ms |
| Particles | 1.5 ms | 0.08 ms |
| Everything together | 11 ms | 4.3 ms |

All values come from build 732f2ff5, except for the temporal anti-aliasing from 0.1.582. In `BattleStress`, the town, everything together takes 4.5 ms at 40 m and 3.9 ms at 120 m, and in `BattleOpenField` 3.2 and 4.7 ms.

## Baseline of 0.1.580

95th percentile of the GPU time of the whole frame in milliseconds, clear day, two independent runs:

| Scene | 40 m | 120 m | 420 m | 1,000 m |
| --- | ---: | ---: | ---: | ---: |
| `BattleVillage` | 4.0 / 4.0 | 4.1 / 4.9 | 0.9 / 0.9 | 1.0 / 0.7 |
| `BattleOpenField` | 1.5 / 1.5 | 1.2 / 1.1 | 0.9 / 0.9 | 0.9 / 0.7 |
| `BattleStress` | 11.8 / 10.6 | 16.6 / 16.4 | 1.1 / 0.9 | 1.0 / 1.0 |

- The town is expensive close up because of its shadows: 8.9 to 9.9 ms at 40 m and 8.0 to 8.2 ms at 120 m. In the village they already use the whole shadow budget.
- Measured with driver 32.0.15.9653, without vertical sync, 64 warmup frames, 512 frames per picture of which 257 to 512 returned a GPU time.
- The GPU clock was not fixed. The median of the village at 120 m differs by 36 % between the runs (3.2 and 4.4 ms), so a change needs several runs before a small difference means anything.
- All 12 pictures of the second run have exactly the same pixels as those of the first.

## Shadows with several views

The change is described in [Shadow views along the visible ground](adr/ShadowViewsAlongTheVisibleGround.md). Both versions were measured on the same day at 1920 x 1080 on a clear day. The values are the 95th percentile of the GPU time of the shadow pass in milliseconds, lowest to highest run. Medium has three runs before and two after, Low has one each.

| Scene, distance | Medium before | Medium after | Low before | Low after | High after |
| --- | ---: | ---: | ---: | ---: | ---: |
| `BattleVillage`, 40 m | 0.9 to 1.5 | 2.0 to 2.9 | 1.4 | 1.3 | 1.9 |
| `BattleVillage`, 120 m | 1.5 to 1.9 | 0.8 to 1.3 | 1.8 | 1.2 | 1.1 |
| `BattleOpenField`, 40 m | 0.5 to 0.6 | 0.7 to 1.1 | 0.4 | 0.1 | 0.8 |
| `BattleOpenField`, 120 m | 0.2 | 0.1 to 0.2 | 0.2 | 0.1 | 0.2 |
| `BattleStress`, 40 m | 5.5 to 8.7 | 2.7 to 3.4 | 7.9 | 2.1 | 4.0 |
| `BattleStress`, 120 m | 4.4 to 6.9 | 6.4 to 11.6 | 3.4 | 4.2 | 9.1 |

- At 420 m and 1,000 m the pass takes at most 0.12 ms in every scene and preset.
- The village at 40 m exceeds the budget in one of two runs. Its median is 1.2 to 1.8 ms.
- The town at 120 m got more expensive, in Low as well. The median in Medium is 5.8 to 6.2 ms, compared with 4.1 to 6.3 ms before. The highest value after the change comes from one run with an outlier.
- In Low, the town at 120 m still reaches the limit of 1,024 casters, so its smallest objects have no shadow there.
- The GPU clock was not fixed.

## Ambient occlusion

The effect is described in [Ambient occlusion of the sky light](adr/AmbientOcclusionOfTheSkyLight.md). Measured at 1920 x 1080 on a clear day. The values are the 95th percentile of the GPU time of the occlusion pass in milliseconds. Medium shows the lowest to highest of its two or three runs, High has one run. The preset Low has no occlusion and no cost.

| Scene | Preset | 40 m | 120 m | 420 m | 1,000 m |
| --- | --- | ---: | ---: | ---: | ---: |
| `BattleVillage` | Medium | 0.2 to 0.5 | 0.5 | 0.3 to 0.9 | 0.3 to 0.5 |
| `BattleVillage` | High | 0.5 | 0.5 | 0.5 | 0.7 |
| `BattleOpenField` | Medium | 0.2 to 0.6 | 0.4 to 0.6 | 0.4 to 0.8 | 0.2 to 0.7 |
| `BattleOpenField` | High | 0.6 | 0.6 | 0.7 | 0.5 |
| `BattleStress` | Medium | 0.5 | 0.4 | 0.8 | 0.7 |
| `BattleStress` | High | 0.5 | 0.6 | 0.9 | 0.7 |

- Every value is within the budget of 1.0 ms. The median is between 0.1 and 0.7 ms.
- `BattleStress` has only one run in Medium at 120 m, 420 m and 1,000 m.
- With 75 % resolution the pass took 0.4 to 0.5 ms at 120 m. The runs differ by more than that, so these numbers do not show a saving.
- The GPU clock was not fixed. Two runs of the town at 120 m with the same settings took 8.9 and 18.8 ms for the whole frame (median), so the cost cannot be read from the difference of the totals.
- Another measurement ran on the machine at the same time. Medium was therefore measured again at 40 m, twice and undisturbed: 0.4 to 0.5 ms in all three scenes.
- Two of the three Medium runs stopped because a repeated picture differed: one and two color channels in the whole picture, by one step of 255. A later check found no difference in 39 repetitions, with and without occlusion, in `BattleOpenField` and `BattleStress` at all four distances. The cause of the two cases is not known.

## Temporal antialiasing

The method is described in [Temporal antialiasing](adr/TemporalAntialiasing.md). No preset selects it. Measured at 1920 x 1080 on a clear day in Medium, with nothing else running.

The blend takes 0.10 to 0.15 ms (median) and at most 0.18 ms (95th percentile) in all three scenes and at all four distances. The budget is 0.8 ms. The runs differ too much to read a cost from the time of the whole frame.

The next table compares `Temporal` with the spatial mode `High` in `BattleVillage` along the camera path `Sweep`. Flicker is the average difference in brightness between neighboring pictures without the interface, in steps of 255. Sharpness is the average strength of a Laplace filter in picture 24.

| Distance | Flicker, High | Flicker, Temporal | Sharpness, High | Sharpness, Temporal |
| --- | ---: | ---: | ---: | ---: |
| 40 m | 6.6 | 6.5 (-2 %) | 6.0 | 4.5 (-24 %) |
| 120 m | 4.7 | 4.2 (-10 %) | 7.8 | 5.4 (-30 %) |
| 420 m | 1.6 | 1.4 (-16 %) | 5.6 | 4.3 (-23 %) |
| 1,000 m | 1.5 | 1.0 (-32 %) | 5.6 | 4.0 (-28 %) |

- Both numbers have a flaw. A sharper picture changes more when the camera moves, and flickering pixels count as sharpness.
- By eye the fence at 120 m is much calmer: its slats stay even instead of changing from picture to picture. Gravel, roofs, hedges and small parts of vehicles are softer.
- Sharpening is a compromise. Without it, flicker falls by 7 to 41 % and sharpness by 34 to 41 %. With 0.5 instead of 0.35, flicker falls by 0 to 26 %.
- Sharpening darkens 0.05 to 0.07 % of the pixels by more than 8 steps below their surroundings. This is only visible in strong enlargement.
- 39 repetitions of one picture in `BattleOpenField` at 40 m are equal.
- Units stood still in these pictures. That moving objects leave no trail is covered by a test, not by a recording.


## Ground cover

The cover is described in [Ground cover around the camera](adr/GroundCoverAroundTheCamera.md). Measured at 1920 x 1080 on a clear day in Medium. The values are the GPU time of all vegetation in milliseconds: the higher median of two runs, and the higher 95th percentile in brackets.

| Scene | Cover | 40 m | 120 m | 420 m | 1,000 m |
| --- | --- | ---: | ---: | ---: | ---: |
| `BattleVillage` | Off | 0.02 (0.02) | 0.05 (0.05) | 0.09 (0.10) | 0.10 (0.10) |
| `BattleVillage` | Medium | 0.12 (0.29) | 0.21 (0.37) | 0.09 (0.10) | 0.10 (0.10) |
| `BattleOpenField` | Off | 0.19 (0.25) | 0.16 (0.18) | 0.13 (0.13) | 0.09 (0.10) |
| `BattleOpenField` | Medium | 0.21 (0.25) | 0.37 (0.51) | 0.13 (0.13) | 0.09 (0.09) |
| `BattleStress` | Off | 0.17 (0.18) | 0.23 (0.23) | 0.17 (0.17) | 0.14 (0.17) |
| `BattleStress` | Medium | 0.35 (0.36) | 0.29 (0.30) | 0.17 (0.19) | 0.14 (0.14) |

- The budget for vegetation is 2.0 ms. The cover ends before 420 m, so it costs nothing there.
- In the village at 120 m, Low takes 0.13 ms, Medium 0.21 ms and High 0.28 ms. They draw 0.4, 0.9 and 1.3 million triangles.
- The processor needs 0.01 to 0.04 ms for the patches while the camera rests, and 0.05 to 0.10 ms while it moves.
- The time of the whole frame differs more between two equal runs than between Off and Medium.
- Along the camera path `Sweep` the difference between Off and Medium changes by at most 0.08 steps of 255 from one picture to the next, so nothing appears suddenly.
- 39 of 40 repeated pictures are equal. In one, a single color channel of one pixel differs by one step.
- These numbers are from before the cover received the light of fires and lamps. A second measurement with that light gave 0.41 ms (0.42) for `BattleStress` at 40 m, 0.21 ms (0.22) for `BattleVillage` and 0.34 ms (0.37) for `BattleOpenField` at 120 m, all in Medium. At night the values differ by at most 0.03 ms.

[The village at 120 m without cover and with Medium](evidence/ground-cover/village-off-medium.jpg), drawn by the software adapter.

## Forests

The trees and shrubs that carry their own detailed shapes, measured on the reference machine at 1920 x 1080 in Medium over 512 pictures. The values are GPU milliseconds: the higher median of two runs, and the higher 95th percentile in brackets. "Off" and "Medium" are the settings of the ground cover. "Shadows" is the sum of all three passes and "Frame" the whole picture, both with cover.

| Scene | Time | Zoom | Vegetation, cover Off | Vegetation, cover Medium | Shadows | Frame |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| `MapForest` | Day | 40 m | 0.98 (1.26) | 1.38 (1.77) | 1.37 (1.69) | 3.66 (4.53) |
| `MapForest` | Day | 120 m | 1.42 (1.83) | 1.65 (2.01) | 1.30 (1.57) | 3.94 (4.68) |
| `MapForest` | Night | 40 m | 0.95 (1.25) | 1.34 (1.72) | 1.35 (1.66) | 3.56 (4.37) |
| `MapForest` | Night | 120 m | 1.42 (1.81) | 1.69 (2.13) | 1.34 (1.58) | 4.03 (4.82) |
| `BattleStress` | Day | 40 m | 0.37 (0.47) | 0.68 (0.81) | 1.48 (1.74) | 3.67 (4.26) |
| `BattleStress` | Day | 120 m | 0.40 (0.51) | 0.49 (0.62) | 1.49 (1.82) | 3.47 (4.22) |
| `BattleStress` | Night | 40 m | 0.80 (1.03) | 1.55 (2.00) | 1.51 (1.83) | 5.15 (6.47) |
| `BattleStress` | Night | 120 m | 0.61 (0.79) | 0.75 (0.82) | 1.48 (1.66) | 3.99 (4.28) |
| `BattleVillage` | Day | 40 m | 0.03 (0.04) | 0.12 (0.15) | 1.17 (1.50) | 2.77 (3.46) |
| `BattleVillage` | Day | 120 m | 0.14 (0.19) | 0.34 (0.42) | 1.15 (1.44) | 2.70 (3.30) |
| `BattleVillage` | Night | 40 m | 0.04 (0.05) | 0.13 (0.17) | 1.19 (1.56) | 2.92 (3.71) |
| `BattleVillage` | Night | 120 m | 0.15 (0.19) | 0.36 (0.48) | 1.13 (1.44) | 2.70 (3.41) |
| `BattleOpenField` | Day | 40 m | 0.24 (0.31) | 0.26 (0.32) | 1.12 (1.46) | 2.50 (3.16) |
| `BattleOpenField` | Day | 120 m | 0.18 (0.23) | 0.39 (0.49) | 1.17 (1.48) | 2.69 (3.34) |
| `BattleOpenField` | Night | 40 m | 0.29 (0.38) | 0.31 (0.40) | 1.15 (1.46) | 2.69 (3.36) |
| `BattleOpenField` | Night | 120 m | 0.21 (0.25) | 0.46 (0.56) | 1.16 (1.48) | 2.86 (3.48) |

- At 420 m the forest edge takes 0.50 to 0.53 ms and at 1,000 m 0.24 to 0.25 ms. The battles stay at or below 0.27 ms there.
- The budget for vegetation is 2.0 ms. The forest edge at 120 m is slightly above it at the 95th percentile (2.01 ms by day, 2.13 ms at night), `BattleStress` at night from 40 m reaches exactly 2.00 ms, everything else is below.
- The slowest frame has 6.47 ms at the 95th percentile. The target is 11 ms.
- Without any plants the forest edge at 120 m needs 1.79 instead of 3.75 ms for the frame, and 0.91 instead of 1.30 ms for the shadows.

## Unit contrast

How far units stand out from the ground, measured with the reference scene `UnitContrast` at 1920 x 1080 in Medium. The value is the color difference (CIE 1976 ΔE) between every pixel of a unit and the average color of the ground around it, averaged over all units of a ground. Higher is better. "Before" is the light of 0.1.582, "after" the [color moods and the light for units](Graphics.md#match-daylight). Dusk and night should reach at least the value of a clear day before the change.

| Distance, ground | Clear day before | Clear day after | Overcast before | Overcast after | Dusk before | Dusk after | Night before | Night after |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 120 m, grass | 26.9 | 29.5 | 19.8 | 25.0 | 20.7 | 30.3 | 14.6 | 28.4 |
| 120 m, dirt | 30.2 | 33.5 | 22.7 | 28.9 | 25.1 | 35.1 | 18.3 | 31.6 |
| 120 m, rock | 27.9 | 30.6 | 21.8 | 28.1 | 21.9 | 31.1 | 15.4 | 32.5 |
| 120 m, concrete | 34.0 | 37.0 | 27.0 | 33.5 | 27.6 | 38.3 | 22.2 | 41.1 |
| 420 m, grass | 21.0 | 22.9 | 14.0 | 16.6 | 15.8 | 21.7 | 13.4 | 23.7 |
| 420 m, dirt | 25.9 | 28.8 | 18.4 | 21.8 | 21.4 | 28.0 | 19.0 | 28.3 |
| 420 m, rock | 23.8 | 26.1 | 17.0 | 20.6 | 18.5 | 25.3 | 15.3 | 29.7 |
| 420 m, concrete | 29.2 | 32.0 | 21.9 | 26.1 | 23.7 | 31.7 | 20.9 | 37.2 |

Since then night and overcast have a [darker ground](Graphics.md#match-daylight), and the models and materials of the scene have changed too, so this table describes an earlier state. Measured again on the reference machine, overcast with commit `2807b018` and the other three with `dcb01896`:

| Distance, ground | Clear day | Overcast | Dusk | Night |
| --- | ---: | ---: | ---: | ---: |
| 120 m, grass | 30.2 | 28.1 | 33.1 | 30.7 |
| 120 m, dirt | 31.1 | 29.3 | 33.3 | 29.6 |
| 120 m, rock | 29.7 | 29.2 | 32.0 | 31.7 |
| 120 m, concrete | 37.0 | 37.3 | 40.0 | 41.4 |
| 420 m, grass | 22.5 | 20.5 | 23.5 | 27.2 |
| 420 m, dirt | 24.2 | 23.0 | 25.9 | 28.3 |
| 420 m, rock | 23.8 | 23.2 | 25.2 | 30.7 |
| 420 m, concrete | 27.8 | 27.4 | 29.8 | 34.9 |

The brightness of the same open place against a clear day, with software rendering:

| Ground | Overcast earlier | Overcast now | Night earlier | Night now |
| --- | ---: | ---: | ---: | ---: |
| Grass | 106 % | 78 % | 82 % | 57 % |
| Dirt | 107 % | 81 % | 89 % | 62 % |
| Concrete | 109 % | 84 % | 90 % | 66 % |
| Village street, `BattleVillage` | 106 % | 80 % | 88 % | 62 % |

- The goal is met everywhere. Dusk on grass at 420 m is the closest case.
- Overcast had no goal at first. It should not fall below its earlier values. It was up to 2.0 below them on dirt, rock and concrete until it got more contrast and color. Now it is above them on every ground, closest on dirt at 120 m (29.3 against 28.9).
- The composition takes 0.05 ms longer (median 0.11 ms before, 0.16 ms after, one run each).
- The metric counts pixels. It says nothing about the shape of a unit or about symbols and owner marks.
- At night fires no longer burn out the ground: in `BattleStress` at 40 m, 13 % of the pixels have a color channel at its limit, in `BattleVillage` at 120 m 0.7 %. Up to 3.1 % of the pixels are almost black, mostly roofs in shadow.
