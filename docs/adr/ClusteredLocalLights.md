# Clustered local lights

Replaces the ground grid of [Bounded local lights](BoundedLocalLights.md). The sources of light and their rules stay the same.

## Context

Up to 128 lights were sorted into a grid on the ground, and each square named at most eight of them. A large battle at night has far more fires, flashes and lamps than that. Water stayed dark, and no light threw a shadow. The renderer has compute passes now.

## Decision

- **Clusters:** the picture is divided into 32 x 16 tiles and 16 slices by distance. The slices cover only the part of the view that holds lights. One compute dispatch enters every light into all clusters that it can reach, with one bit per light. A cluster can hold all 1,024 lights, so a full list cannot drop one.
- **One set of lists:** terrain, objects, plants, ground cover, water and smoke read the same buffer through `LocalLightLists.hlsli`. A material looks up its cluster and visits only the lights whose bit is set.
- **Far lights stand together:** a light with a radius below 1.2% of the picture height joins the others in its square of 32 m. The group is one light with the brightness and the extent of all its members. Between 1.2% and 2.4% a light moves over gradually, so nothing jumps while the camera moves.
- **Limits fade:** the most important 1,024 lights are kept, and at most 24 of them reach one place on the ground. Lights within 15% of the first rejected one fade as a whole. A cluster never cuts a light, so no edge becomes visible.
- **Shadows:** the most important lasting lights near the camera throw shadows, four at Medium and eight at High and Ultra. Boxes stand in for up to 16 vehicles, buildings and houses around each of them. The pixel shader measures the way through each box. The longer it is, the darker the shadow, which gives soft edges. Shadows appear with the darkness of the preset: none by day, full at night.

## Alternatives

- **Shadow maps for local lights** would show the exact outline and also hills and trees. Each light needs up to six more views, and the selection, residency and kept shadows of the scene are prepared for the cascades of the sun only. The boxes cost nothing when no light needs them and need no memory for maps.
- **Lists of light numbers** instead of bits are shorter for few lights but need a limit per cluster or a second pass that counts.
- **Tiles without slices** put all lights behind each other into one list, which is long when the camera looks along the front.

## Rules

- Lights and boxes come only from the copied, viewer-authorized snapshot and from the public scenery of the map. Nothing is kept between frames, so neither a light nor a shadow can give away what the player does not see.
- `GraphicsLocalLightFrame.WriteClusters` calculates the same clusters on the processor. Frames whose evidence is recorded use it because they cannot compute, and the tests compare both with a direct calculation over all lights.
- The lists need directional shadows, as before. With the feature off, the shaders and images are the same as without it.
- A shader includes `LocalLightFrame.hlsli`, puts `LOCAL_LIGHT_FRAME` into its constants at b1 behind the shadow frame, and includes `LocalLightLists.hlsli` after them. Its pipeline sets `LocalLightReceiver`.

## Consequences

- The lists take 1.1 MB on the graphics card. The processor writes 37 KB per frame.
- Hills, trees and infantry do not stop the light of a fire. Shadows have the outline of a box.
- Smoke is lit but not shaded by the boxes.
- [Lasting battle marks](LastingBattleMarks.md) use the same clusters and buffer for the marks near the camera.
- The time on a graphics card is an open measurement. The software renderer of the test environment says nothing about it.
