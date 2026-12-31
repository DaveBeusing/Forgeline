# Breakable plants and small objects

Tanks leave lanes through gardens, and shells leave clearings in woods. The traces stay for the whole match and after loading. They never stop or slow a unit: a dense wood of large trees is still an obstacle for the navigation, and everything else gives way.

## What breaks

| Object | A tracked vehicle drives over it | A shell explodes at it |
| --- | --- | --- |
| Hedges, bushes, fences | fall over in the direction of the drive | gone |
| Street lamps, power poles, antennas | fall over | fall away from the burst |
| Trees up to 9 m | fall over | a stump, or a bare trunk on the ground |
| Taller trees | stay | a stump, or a bare trunk on the ground |
| Cars | pressed flat | burnt out |
| Vans | pressed flat | burnt black |
| Lorries, buses | stay | burnt black |
| Things in yards, hay bales | pressed flat | gone |
| Containers, boulders, crops, houses | stay | stay, [houses have rules of their own](SettlementBuildingDestruction.md) |

- A lane is 3.8 m wide. Wheeled vehicles and infantry break nothing, so supply trucks do not clear the lamps of a street.
- Artillery breaks things within 60 % of its damage radius, other shells and rockets within 3 m. Bullets and bursts more than 8 m above the ground break nothing.
- Long things such as fences break as a whole if one of three places along them is hit.
- A broken hedge, fence or tree no longer gives [cover](CoverAndVisualOcclusion.md#cover-beside-walls-wrecks-trees-and-in-craters).

## Simulation

`SceneryDamage` stores broken places and not broken objects, because only the picture knows every wild plant. A chunk of 256 m has 80 × 80 places with one bit for each kind of break, and one direction for four places together. A chunk without any break takes no memory, a full one 3,200 bytes.

`SceneryFates` decides what becomes of an object. The cover of the match and the picture ask the same function.

`SceneryKnowledge` keeps for each side what it has seen. A break in sight is known at once. One out of sight is learned when somebody looks there, and then everything lies there already. The picture reads only this copy.

A map of 4,096 m where every chunk is broken takes 1.6 MB with two sides. 80 tanks that drive through a wood cost 0.24 ms per tick in a Linux container, together with the knowledge of two sides (`SceneryDamageTests`).

Both states belong to the checkpoint, in the domains `world.scenery_breaks.v1` and `world.scenery_knowledge.v1`, and only if something is broken. Loading runs the commands again and needs no other data.

## Picture

`SceneryRemovals` turns the known places into the fate of single items. What a player sees happening falls in 0.4 to 1.5 seconds, depending on its height, faster and faster, and comes to rest along the slope of the ground. At most 512 things fall at the same time. After loading or for another observer they lie there at once.

The graphics card gets one word for each item in a group of 64 that has a broken one: its fate, its direction and its angle now and in the picture before. The shader lays the item down, picks the model of the remains and tells the picture how far it has moved. Without the graphics card, `SceneryRuins` does the same on the processor. A test compares both.

Remains use models that exist: stumps and dead trees of the forest kit and the burnt car. Kept shadow maps follow falling things twice per second.

![A garden before and after](evidence/breakable-scenery/before-after.jpg)

![A wood before and after](evidence/breakable-scenery/forest.jpg)

Fallen trunks do not block roads, and wood is no resource.
