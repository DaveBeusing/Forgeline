# Smoke lighting and trails

The complete comparison matrix contains 64 paired WARP cases across BattleVillage and BattleStress, Low and Medium, four daylight presets, and 40, 120, 420 and 1,000 m. Each capture request uses two repeated frames and passes structural qualification. The 16 paired 120 m views are included below. The full matrix remains in the task qualification artifacts.

Runtime payload equality and both image hashes are recorded per case in [comparison.json](comparison.json). The captured runtime code is pinned to the baseline and current revisions. Each recorded case retains its captured source identity. [Baseline source](https://github.com/DaveBeusing/Forgeline/commit/6645d2b10795b0e85d907c345b043985d4bf6c26) · [Current source](https://github.com/DaveBeusing/Forgeline/commit/29cc1cb2eb964d512bd0aa2217efc3f77d6f3114)

Native reference-machine performance remains tracked in [#583](https://github.com/DaveBeusing/Forgeline/issues/583).

| Daylight | Case | Before | After |
| --- | --- | --- | --- |
| ClearDay | BattleStress-640x360-Low-CloseTactical | [Before](images/before/ClearDay-far-BattleStress-640x360-Low-CloseTactical.png) | [After](images/after/ClearDay-far-BattleStress-640x360-Low-CloseTactical.png) |
| ClearDay | BattleStress-640x360-Medium-CloseTactical | [Before](images/before/ClearDay-far-BattleStress-640x360-Medium-CloseTactical.png) | [After](images/after/ClearDay-far-BattleStress-640x360-Medium-CloseTactical.png) |
| ClearDay | BattleVillage-640x360-Low-CloseTactical | [Before](images/before/ClearDay-far-BattleVillage-640x360-Low-CloseTactical.png) | [After](images/after/ClearDay-far-BattleVillage-640x360-Low-CloseTactical.png) |
| ClearDay | BattleVillage-640x360-Medium-CloseTactical | [Before](images/before/ClearDay-far-BattleVillage-640x360-Medium-CloseTactical.png) | [After](images/after/ClearDay-far-BattleVillage-640x360-Medium-CloseTactical.png) |
| Dusk | BattleStress-640x360-Low-CloseTactical-Dusk | [Before](images/before/Dusk-far-BattleStress-640x360-Low-CloseTactical-Dusk.png) | [After](images/after/Dusk-far-BattleStress-640x360-Low-CloseTactical-Dusk.png) |
| Dusk | BattleStress-640x360-Medium-CloseTactical-Dusk | [Before](images/before/Dusk-far-BattleStress-640x360-Medium-CloseTactical-Dusk.png) | [After](images/after/Dusk-far-BattleStress-640x360-Medium-CloseTactical-Dusk.png) |
| Dusk | BattleVillage-640x360-Low-CloseTactical-Dusk | [Before](images/before/Dusk-far-BattleVillage-640x360-Low-CloseTactical-Dusk.png) | [After](images/after/Dusk-far-BattleVillage-640x360-Low-CloseTactical-Dusk.png) |
| Dusk | BattleVillage-640x360-Medium-CloseTactical-Dusk | [Before](images/before/Dusk-far-BattleVillage-640x360-Medium-CloseTactical-Dusk.png) | [After](images/after/Dusk-far-BattleVillage-640x360-Medium-CloseTactical-Dusk.png) |
| Night | BattleStress-640x360-Low-CloseTactical-Night | [Before](images/before/Night-far-BattleStress-640x360-Low-CloseTactical-Night.png) | [After](images/after/Night-far-BattleStress-640x360-Low-CloseTactical-Night.png) |
| Night | BattleStress-640x360-Medium-CloseTactical-Night | [Before](images/before/Night-far-BattleStress-640x360-Medium-CloseTactical-Night.png) | [After](images/after/Night-far-BattleStress-640x360-Medium-CloseTactical-Night.png) |
| Night | BattleVillage-640x360-Low-CloseTactical-Night | [Before](images/before/Night-far-BattleVillage-640x360-Low-CloseTactical-Night.png) | [After](images/after/Night-far-BattleVillage-640x360-Low-CloseTactical-Night.png) |
| Night | BattleVillage-640x360-Medium-CloseTactical-Night | [Before](images/before/Night-far-BattleVillage-640x360-Medium-CloseTactical-Night.png) | [After](images/after/Night-far-BattleVillage-640x360-Medium-CloseTactical-Night.png) |
| Overcast | BattleStress-640x360-Low-CloseTactical-Overcast | [Before](images/before/Overcast-far-BattleStress-640x360-Low-CloseTactical-Overcast.png) | [After](images/after/Overcast-far-BattleStress-640x360-Low-CloseTactical-Overcast.png) |
| Overcast | BattleStress-640x360-Medium-CloseTactical-Overcast | [Before](images/before/Overcast-far-BattleStress-640x360-Medium-CloseTactical-Overcast.png) | [After](images/after/Overcast-far-BattleStress-640x360-Medium-CloseTactical-Overcast.png) |
| Overcast | BattleVillage-640x360-Low-CloseTactical-Overcast | [Before](images/before/Overcast-far-BattleVillage-640x360-Low-CloseTactical-Overcast.png) | [After](images/after/Overcast-far-BattleVillage-640x360-Low-CloseTactical-Overcast.png) |
| Overcast | BattleVillage-640x360-Medium-CloseTactical-Overcast | [Before](images/before/Overcast-far-BattleVillage-640x360-Medium-CloseTactical-Overcast.png) | [After](images/after/Overcast-far-BattleVillage-640x360-Medium-CloseTactical-Overcast.png) |

## Low sun

These paired views face the low sun at yaw 296.565 degrees. The baseline source is 6645d2b1 and the current source is b20fa727. Smoke retains dark cores with illuminated edges in the current views.

| Case | Before | After |
| --- | --- | --- |
| BattleStress-640x360-Medium-CloseTactical-Dusk-Yaw296.565 | [Before](images/before/low-sun-BattleStress-640x360-Medium-CloseTactical-Dusk-Yaw296.565.png) | [After](images/after/low-sun-BattleStress-640x360-Medium-CloseTactical-Dusk-Yaw296.565.png) |
| BattleVillage-640x360-Medium-CloseTactical-Dusk-Yaw296.565 | [Before](images/before/low-sun-BattleVillage-640x360-Medium-CloseTactical-Dusk-Yaw296.565.png) | [After](images/after/low-sun-BattleVillage-640x360-Medium-CloseTactical-Dusk-Yaw296.565.png) |

## Supplemental local cost

Two native runs per revision use Dusk, Medium, 1920 x 1080 and 120 m, with 64 warmups and 512 CPU frames per case. Completed GPU observations range from 477 to 498. In BattleStress, particle-pass GPU p95 changes from 0.0488–0.0490 ms to 0.1094 ms. Complete-frame GPU p95 ranges from 3.1233–3.1311 ms before and 3.0180–3.1366 ms after. These fixed-scene observations include normal run variance. The named reference-machine acceptance remains tracked in #583.

The source commits, completed sample counts and per-run measurements are recorded in [native-summary.json](native-summary.json). Hardware identification and raw frame streams remain with the task qualification artifacts.

The later Low admission change reserves the authoritative sight bases before volumetric puffs. Its 64-cloud regression and rendered one-meter boundary tests cover the changed admission behavior.
