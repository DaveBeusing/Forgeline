# Shadow views along the visible ground

Status: Accepted. Replaces the single map of [Directional Shadow Depth and Contact Occlusion](DirectionalShadowDepthAndContactOcclusion.md). Its rules for ownership, authorized casters, contact occlusion and evidence still apply.

## Context

One shadow map covered a fixed square around the camera target. At 40 m a texel of 0.44 m blurred the shadow of a soldier into a spot. At 1,000 m the shadows ended in the middle of the picture. The town of the reference battle spent half of its GPU time on shadows, because the map also held everything that the camera could not see.

## Decision

- The shadows follow the ground that the camera sees. Low has one view, Medium three and High four. Each view covers a longer stretch of the visible ground than the one before.
- All views share the light direction, the depth range and the strength. They differ only in offset and size, so a shader needs one matrix and one small vector per view.
- Views move in whole texels, and their size changes in fixed steps. Shadow edges therefore stand still while the camera moves.
- The views lie side by side in one map instead of an array of textures. The pass, the frame graph, diagnostics and captures keep handling one target.
- The last part of a view blends into the next one, so there is no visible line between them.
- Medium and High compare 16 depths per pixel instead of 4. This gives soft edges without stairs.
- An object that lies completely inside an earlier view is not drawn into later ones. An object smaller than 1.5 texels is left out as well, because its shadow would only flicker.
- Terrain and scenery whose shadow cannot fall into the picture are not loaded for a view. The square of a view reaches far beyond the visible ground at its corners.
- Limits for casters and draws apply to each view. If a limit is reached, the largest objects on screen go first.
- Low keeps one view and four comparisons and is meant for weak graphics cards.

## Alternatives

- **A larger single map:** four times the memory halves the texel, but the camera distance changes by a factor of 25.
- **A texture array:** cleaner to address, but every consumer of the shadow target would need slices for no better picture.
- **Virtual shadow maps:** much better detail for a very large amount of work. The camera looks down at moderate distances, so a few views are enough.

## Consequences

- An object on the border of two views is drawn twice.
- Medium uses 48 MiB of shadow depth instead of 16 MiB. High stays at 64 MiB, and Low at 4 MiB.
- New casters have to be drawn once per view and may ask an earlier view whether it already shows them completely.
- [Kept shadows](KeptShadows.md) lets the views behind the first keep what does not move.
- The measured cost is in [Visual budgets](../VisualBudgets.md).
