# Output with a wide brightness range

Status: Accepted.

## Context

The scene is calculated with light far above white, but the window took 8 bits per color and ended at white. The inside of an explosion, the sun on metal and tracers became one bright spot. Many displays can show 400 to 1,500 nits, while ordinary white is meant for about 200.

## Decision

- **One picture, one more step.** The whole frame is drawn as before, with the same pipelines and 8 bits, into a target of its own. A last pass turns it into the signal of the display: 10 bits, the wide colors of BT.2020 and the PQ curve. On an ordinary display neither the target nor the pass exists.
- **Below white nothing changes.** The scene keeps its color table, exposure and glow. White lies at 203 nits. Only above it the curve goes on with the same slope and bends towards the brightest light of the display.
- **The interface has its own brightness.** The alpha of the window picture collects how much of each pixel belongs to the interface. The last pass uses it to mix both with their own brightness, also behind half-transparent panels.
- **The display decides.** The device asks once a second whether the monitor with the window has HDR switched on in Windows, and changes the swap chain in either direction while the game runs. If a change fails, it returns to the ordinary output.
- **Off by default.** The player turns it on. Without a suitable display the setting is not offered and says why. A saved choice comes back together with the display.
- **The player finds the peak with a picture.** Displays often report wrong values. An inner square has the chosen brightness, and the area around it is as bright as the display can get. When the inner square just disappears, the value is right. Brightness changes are visible before they are applied.
- **Captures stay ordinary.** Screenshots, reference captures and tests use the picture before the last pass.

## Alternatives

- **Draw everything in the wide range:** one pass less, but every interface and particle pipeline would exist twice and blend differently. Colors would shift between both outputs.
- **16-bit window with linear light:** simple, but needs twice the memory for the window, and Windows then converts each picture itself.
- **Expand the finished 8-bit picture:** works without the scene, but light that was cut off at white does not come back, and gradients get steps.

## Consequences

- With HDR on, a frame needs 4 more bytes per pixel, a finished scene with 16 bits per color, and one more pass over the window. The cost on real hardware is measured with the other open values in #623.
- Only the game asks for the share of the interface. Tools and tests keep their pipelines.
- An interface pipeline that blends has to keep the alpha rule of `AddsShare`. The device sets it for every pipeline that blends into the window.
- The first change to HDR creates pipelines and takes a moment. Their shaders are part of the package.
- The picture on a real HDR display has not been looked at yet. That is also part of #623.

[Compared pictures](../evidence/hdr-output/compared.jpg) of a battle at dusk, enlarged: ordinary output on the left. In the middle and on the right the same picture is darkened, once from the ordinary output and once from HDR output for a display with 1,000 nits. Both are equal below white, and inside the explosion only HDR still has detail.
