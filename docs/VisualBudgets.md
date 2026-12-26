# Visual budgets and reference battles

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

Three frozen battles show how a crowded battlefield looks and what it costs. Every change of the picture is compared and measured with them, under the same conditions.

## The battles

All three stand on the settled Central Divide map, so houses, streets, fields, trees and ground detail are the ones of a match. Both sides have equal numbers and face each other across a front in the middle of the picture. Nobody shoots while the picture is set up; muzzle flashes and explosions are placed effects.

| Scene | Place | Squads | Vehicles | Effects | Also |
| --- | --- | ---: | ---: | ---: | --- |
| `BattleVillage` | a village with yards | 24 | 8 | 18 | 4 wrecks, craters and scorch marks |
| `BattleOpenField` | fields with tree lines | 10 | 22 | 16 | 10 trenches, 6 wrecks, more craters |
| `BattleStress` | a town | 200 | 80 | 60 | 12 wrecks |

Half of the effects are smoke and fire that keep burning, the other half have just started. The seeds are fixed. The camera looks at the same point from 40, 120, 420 and 1,000 m.

`BattleReferenceSceneTests` checks these numbers and that the same battle is built every time. A change of a battle needs a new `Version` in `BattleReferenceScene`, new pictures and a new baseline below.

## Render all pictures

Build the committed revision and the runtime assets first, then run one command:

```powershell
pwsh ./build/Invoke-RtsReferenceQualification.ps1 -Battle -OutputRoot artifacts/battle
```

It renders the three battles at all four distances in 1920 x 1080 with Medium quality. Every picture is rendered twice and the run fails if a single pixel differs. `contact-sheet.html` in the output folder shows all pictures side by side with their GPU time.

- All daylight presets: add `-Daylights ClearDay,Overcast,Dusk,Night`.
- Other settings: `-Scenes`, `-Profiles`, `-Displays`, `-Samples` and the graphics options work as with `-Capture`.
- Compare with an earlier run: add `-BaselineRoot` with its output folder.
- Without a graphics card: add `-Software -Displays 640x360`. These pictures show the content, but give no timing.

See [Native visual reference evidence](VisualReferenceEvidence.md) for what a capture records.

## Budget

GPU time in `BattleVillage`, 1920 x 1080, Medium, 95th percentile, on the reference machine (NVIDIA RTX PRO 5000 Blackwell Laptop):

| Pass | Budget | Measured in version 0.1.580 |
| --- | ---: | ---: |
| Shadows | 2.0 ms | not measured yet |
| Ambient occlusion | 1.0 ms | does not exist yet |
| Anti-aliasing | 0.8 ms | not measured yet |
| Vegetation | 2.0 ms | not measured yet |
| Terrain and water | 1.5 ms | not measured yet |
| Units and buildings | 2.0 ms | not measured yet |
| Particles | 1.5 ms | not measured yet |
| Everything together | 11 ms | not measured yet |
