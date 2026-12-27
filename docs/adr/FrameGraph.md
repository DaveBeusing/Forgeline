# Passes declare their targets

Status: Accepted. Replaces the part of [Explicit Frame Passes and Scene Composition](ExplicitFramePassesAndSceneComposition.md) that rules out a graph.

## Context

The frame had few passes, so their order and their barriers were written by hand. More than ten passes are planned. By then, a forgotten barrier or a target that is read too early would be the most common error, and one that shows only on some cards.

## Decision

- Every pass declares which targets it reads and writes. Order, barriers and lifetimes follow from that.
- A target has numbered contents. Each pass that writes it produces the next number. So the order is clear even if passes are declared in a different one, and a missing or second writer is found when the graph is built.
- Passes whose result nobody uses are dropped.
- The graph is built only when settings or size change. It knows no device, so tests can check it without one.
- The renderers keep calling the passes themselves. The device checks the order when a pass starts. A frame may leave out passes, for example the shadows in a menu, and barriers follow the passes that really ran.
- All targets lie in one heap. Targets that are never needed at the same time may lie on top of each other. Their first pass clears them.
- Enhanced barriers are used if the driver has them, and older ones otherwise. One class writes both kinds, because a target must never see a mixture.
- Copies of targets for diagnostics are passes too. They are always declared, so taking a picture never changes the memory layout.
- Snapshots that read targets after the frame turn off sharing.

## Consequences

- A new pass needs a declaration in `GameFrame` and a call. It must not write barriers itself.
- Buffers and textures that compute shaders write are still tracked by the command context. They can join the graph once several passes share them.
- Sharing saves little today. At full resolution, scene, depth and shadow map are all needed while the world is drawn. Only a lower world resolution has a fourth target that fits into the memory of the shadow map. Later passes with short-lived targets gain more.
- One queue only. Work on several queues and automatic parallel recording stay out of scope.
