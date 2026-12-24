# Built cover outside the authored areas

## Decision

Trenches give infantry the same kind of protection as an authored cover area, but they are not tactical areas. `TacticalAreaSet` stays authored map data with its limit of 32 areas. `CoverMap` answers every cover question. It asks the authored set first, then the completed trenches, and returns the strongest protection. Protections never multiply.

`FieldCoverSystem` publishes the trenches at the start of the order phase, so orders and damage of the same tick use the same cover. The list is derived from entities with `Fortification` and `CompletedBuilding` in entity order. It is not saved.

## Reasons

- The 32 areas belong to the map artifact, its registered hash and the `world.tactical_areas` checkpoint. Trenches come and go during a match. Writing them into the set would mix match state with map identity.
- Every direct hit on infantry asks for cover. The authored set is scanned from start to end, which is fine for 32 entries but not for up to 128 trenches per player. The built cover is therefore looked up by position in hash cells, so the cost of a hit does not depend on the number of trenches.
- Raising the limit instead would also raise the cost of every sight trace, because screens use the same set. Trenches never hide anything.

## Consequences

- A player can own at most 128 field defences of all kinds. That limit bounds the built cover as well, so no second limit is necessary.
- The F10 sensor layer keeps drawing the authored areas only. A trench is visible as a structure.
- Systems that need cover take a `CoverMap`, not a `TacticalAreaSet`. The authored set remains the source for screens.
- A trench protects from all sides and protects whoever stands in it, like an authored area.

## Alternatives

Dynamic entries in `TacticalAreaSet` and cover that depends on the direction of a wall were rejected. The first one breaks the map identity, the second one needs a ballistic model that no other rule uses.

See [field defences](../BuildingPlacementAndConstruction.md#field-defences) and [cover rules](../CoverAndVisualOcclusion.md#infantry-cover-rule).
