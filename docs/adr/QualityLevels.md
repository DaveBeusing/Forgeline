# Quality levels, relief and recommended settings

Status: Accepted.

## Context

The four levels hardly differed in what they cost: Low took about three quarters of the graphics time of Medium, and Ultra
only 2% more than High. Nothing told players which level suits their machine or what a single setting costs. Most settings
waited for the next match, and a graphics card that was too slow in a large battle stayed too slow.

## Decision

- **Every level has a budget.** `RenderQualityCosts` holds the most time and memory for each level. A test keeps the memory
  within it. The menu shows the same numbers.
- **Low draws fewer pixels.** It is for graphics chips without memory of their own, where pixels cost most. It draws 60% of
  the resolution in each direction, and temporal antialiasing puts several pictures together. A smaller share would lose
  soldiers and tracks seen from far away.
- **Ultra is worth its name.** Shadow maps with 3072 texels, twice the search for ambient occlusion, and denser and further
  ground cover. It uses temporal antialiasing, because it is the calmest picture.
- **Old settings keep their look.** A file from before this change gets explicit values where Low and Ultra mean something
  else now. Selecting a level again removes them.
- **Relief in a fixed order.** `OverloadRelief` watches the graphics time. Only decoration is on its list, so nobody loses
  sight of a unit, a marker, smoke or a warning. All parts can be left out from one picture to the next, without new
  resources. A held frame rate lets the world shrink first. A part that was too much right after it came back waits twice as
  long the next time, up to 160 seconds, so nothing flickers in and out.
- **A short measurement instead of a list of graphics cards.** A list is never complete. `SpeedTest` lets the card calculate
  in the first pictures of the menu. Pictures with little and with much work alternate, and only the difference counts. The
  result is rounded to two steps for each doubling and stored, so every start gives the same advice.
- **All graphics settings apply in a match.** The render thread keeps its device and window and builds everything above them
  again. The simulation does not notice. If that fails, the match goes on with the earlier settings.

## Consequences

- Applying graphics settings in a match costs a moment, because pipelines and textures are loaded again.
- The speed that a level needs (3, 8 and 16 trillion calculations per second for Medium, High and Ultra) is an estimate until
  it was compared with real graphics cards. The numbers are in one place, `GraphicsAdvice.Needs`.
- Measurements and captures keep their settings. They have no relief and refuse a change.
