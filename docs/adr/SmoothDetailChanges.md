# Smooth detail changes and view cards

## Status

Accepted. It changes the last level of [the forest kit](ForestKitAndWoods.md) and the way in which every object changes its detail level.

## Context

Units, buildings and houses jumped from one detail level to the next. Plants blended, but all plants of the same size did so at the same time and were drawn twice for a fifth of the way. Models of units shrank away in the overview while their symbols appeared. The last level of a tree was a pair of crossed planes with one picture from the side and one from above. Houses had no flat level at all and kept up to 646 triangles in the overview.

## Decision

- **One pattern for all changes:** while two levels share an object, a fixed 4 x 4 pattern gives each pixel to one of them. Together they cover every pixel exactly once. No sorting, no transparency.
- **Units and buildings change in 250 ms.** The size on the screen starts the change and a clock finishes it, so an object is never drawn twice for longer. The processor and the graphics card keep the level that goes and the start in one word per object. Shadows change at once. Pictures that must not depend on earlier frames, such as captures, change without a transition.
- **Scenery remembers nothing.** The size alone decides, as before. Every item has limits of its own, up to a quarter above or below the common one, and shares its pixels only within 0.8 percent of its limit. A wood changes tree by tree, and at any moment few trees are drawn twice.
- **Units fade into their symbols** between 1,300 m and 1,800 m and keep their size.
- **View cards:** the last level of trees, bushes, dead trunks and large houses is a card of two triangles that always faces the camera. It shows a picture of the object from about the same direction, out of eight directions around it and four heights. The pixel follows its line of sight through the depth of the picture, which corrects the outline between two directions. Around the middle between them the pattern mixes both pictures.
- **The asset compiler takes the pictures.** A file `*.views.json` names the meshes and materials. The compiler draws them without a graphics card and writes colors, normals with the depth, and the surface. Trees use 64 pixels per picture in one sheet for summer and one for autumn. Houses use 48.
- **Cards are lit and placed like the object.** The normals turn with it. The depth moves every pixel to its place, so a card meets the ground, its neighbors and the shadows like a mesh. Pixels only move back from the front of the card, so hidden cards are still rejected early.
- **Leaves in the gaps of a crown** are darker in the pictures, because a card casts no shadow on itself. The strength is chosen so that a card is as bright as the crown that it replaces.
- **Shadows of cards** turn to the light and show what the light sees.

## Alternatives

- **A changing pattern in every frame** looks smoother with temporal antialiasing and flickers without it. No preset selects temporal antialiasing.
- **Time for scenery too** needs memory for every plant of the map. The own limits give the same picture without it.
- **One element for a group of trees:** the thinning from [plants placed by the graphics card](PlantsPlacedByTheGraphicsCard.md) already keeps the number of distant trees on the screen the same at every distance and lets the remaining ones grow. With two triangles per tree, a merged group would save vertices that cost nothing, and it could no longer lose single trees to buildings.
- **Cards for the buildings of the players:** there are few of them, and they show their state. They keep their coarse meshes.
- **Pictures made on the graphics card at the start** would differ between devices and cost time at every start.

## Consequences

- Between 40 m and 1,930 m, about 0.2 percent of the plants were drawn twice, and 3 percent at the worst height. The limit is 5 percent.
- In a zoom from 50 m to 1,900 m over a wood with houses, no picture differed from the one before it by more than 1.25 times the difference around it. `ZoomPathTests` checks this.
- A distant tree has two triangles instead of eight, a distant house two instead of up to 646.
- The sheets add about 19 MB of graphics memory at full texture detail and are loaded in levels like other textures.
- The first compilation of the sheets takes a few minutes. Blocks that repeat in a texture are now encoded only once, which also speeds up other sheets with empty places.
- Pictures of cards do not follow the wind. At their size a crown moves by less than one pixel.
- The time on a graphics card is an open measurement.
