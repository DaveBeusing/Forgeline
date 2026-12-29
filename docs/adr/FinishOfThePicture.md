# Finish of the picture

## Status

Accepted. It adds to [Bounded Spatial Postprocessing](BoundedSpatialPostprocessing.md), whose single pass stays for the Low preset.

## Context

One pixel shader did haze, tone mapping, color mood, smooth edges and scaling at once. Bright places ended at white and did not shine, slow gradients in haze and at night showed steps, and fine detail stayed soft. With reduced resolution the shader repeated its whole calculation up to twenty times per pixel.

## Decision

- **From Medium on, the picture is finished in steps.** Compute passes make the glow, measure the brightness and turn the scene into display colors with ten bits. A last pass smooths edges, sharpens, scales and writes eight bits. All of them count as `Composition` in the timings.
- **Glow has no threshold.** Its share grows smoothly with brightness, from nothing at ordinary ground to almost everything at fire. The scene is halved up to seven times and joined again, so light spreads narrowly and widely at once. A single glaring pixel counts less within its group, or it would flicker in motion.
- **Glow has an upper limit.** However many fires burn, it adds at most a fixed amount of light. Sixty explosions brighten the ground between them, but it stays far from white.
- **Exposure follows the scene slowly and only a little.** 9,216 samples form a histogram. The darkest 5 % and the brightest 20 % do not count, so fires do not darken the picture. Each time of day names the usual brightness of its scenes and its own limits. Both limits together are never more than a quarter of a stop. No zoom can change more than that, so the picture cannot pump.
- **One color table per look.** White balance, tone mapping, color mood, contrast and saturation are stored for 32 × 32 × 32 colors. The table is filled again only when the look changes. Its places are close together in the dark, where the eye sees most.
- **Fine noise before eight bits.** It is at most one level strong, does not move, and turns the border between two levels into an even mix.
- **Sharpening** brings out detail only where no edge was smoothed, and cannot overshoot by more than a tenth of an edge.
- **Two settings,** Glow and Sharpness, from 0 to 100 %. They also work at Low, which then uses the steps too.
- **Exact colors.** Interface, markers and other display colors never go through table, glow or noise.
- **Frames that record evidence** use the single pass, because the evidence describes direct draws only. Ordinary captures use the steps with a fixed exposure, so repeated captures are equal.

## Measured in tests

| Check | Single pass | Steps |
| --- | ---: | ---: |
| Largest distance from a smooth gradient, in levels | 0.50 | 0.23 |
| Largest change of exposure over ten stops of brightness | none | 0.25 stops |
| Mean difference between both ways without glow, in levels | | below 0.3 |

## Alternatives

- **A fixed brightness from which light glows:** cheaper, but glow then switches on and off with small changes of light.
- **Exposure without narrow limits:** common in first-person games. From above, the picture would get brighter and darker with every zoom.
- **Film grain, dirt on the lens, colored fringes, motion blur and depth of field:** they make small units harder to read.
- **Sixteen bits for the colored picture:** twice the memory, and with the noise nobody sees the difference.

## Consequences

- At 1920 × 1080 the steps need 14 MB more memory. The budget check knows it.
- The time on the reference machine is not measured yet. It is listed with the other hardware checks of the engine work.
