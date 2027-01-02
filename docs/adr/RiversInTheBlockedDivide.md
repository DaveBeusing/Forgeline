# Rivers in the blocked divide

Status: Accepted.

## Context

Both authored maps are cut in half by a strip that no unit can enter. Players saw a grass ridge there and could not tell why their units went around it. The bridge and the ford lay on dry ground.

The ground of the strip is a ridge of up to 57 m. Its height is part of the simulation: it decides about sight and lines of fire. A river needs low ground.

## Decision

- The river is part of the picture only. Its points are in `AuthoredWater`, next to the visual profile of the map.
- Inside the blockers the drawn ground is cut down to a gorge. No unit can stand there, so nothing can float above it.
- In a crossing the drawn ground stays the ground of the simulation. The water there is a shallow layer on it.
- Some resource deposits lie inside the strip on Central Divide, and players can build around them. There the ridge stays whole and the river runs underground. The gorge ends in a round bank toward it: an upright wall looked like the side of a box from above.
- Troops can no longer dig trenches on blocked ground, unless it is a build area. They could never stand there, but a trench needs own troops only within 60 m.
- The large rocks along the divide of Split Basin are not drawn anymore. They marked the blocked ground, which the gorge now does.
- Bridges and fords are always drawn. Before, a bridge was missing until a unit saw it, which left a gap over the water. A bridge that nobody sees is drawn as it was seen last, or intact if it was never seen, and it cannot be selected.
- Waves and foam are computed in the shader. Pinned textures have almost no memory left.

## Alternatives

- **Water on top of the ridge:** water that covers a hill looks wrong from every side.
- **Lower ground in the simulation:** would change sight, lines of fire and the identity of maps, saves and replays.
- **Deeper water in crossings:** units drive on the ground of the simulation and would sink or float.
- **A flat plane per crossing:** the river would end at the edge of every crossing.

## Consequences

- Sight and shots still treat the gorge as a ridge. A tank does not see across it, although the picture shows a gap.
- The deck of a bridge lies on the ground, so the water beside it is very shallow.
- Generated maps have no water. Their drainage only shapes the ground.
