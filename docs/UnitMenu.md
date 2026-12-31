# Unit menu

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

Select a factory and press `U`, or click Units in its ring. The list opens at the edge of the screen in the place of the operations panel, and shows every unit that this factory can build. The world stays visible and usable next to it.

![The list with prices and with values](evidence/unit-menu/list.jpg)

[The same list in German](evidence/unit-menu/german.jpg)

## What the list shows

Units stand in groups by task: infantry, light vehicles, tanks and guns, transport and supply, air defence, drones, helicopters, aircraft. A group follows from the target class and the roles of the unit in `UnitGroups.Of`, so a new unit joins its group without an entry of its own. A group without units takes no room.

| View | What each line shows |
| --- | --- |
| Price | Key, icon, name, price and build time. Missing research or the first missing material takes the place of the price. |
| Values | Key, icon, name, range, front armour, speed and health |

The key `M` and the button in the title switch between the two. The lines under the list describe the unit under the pointer: its price with the stock of the factory, what it is good and weak against, and the keys.

Strengths and weaknesses are not written by hand. They come from the [measured battles at equal cost](UnitDuels.md): a unit is good against another when it won at least a quarter more of the battles than it lost, and the list names the three clearest ones. Units without a weapon and those that can shoot at aircraft only do not count. The table is part of the build, so new results change the menu after the next build. A test fails when a unit has no results.

## Ordering

| Input | Effect |
| --- | --- |
| `1` to `9`, `0`, or a click | Orders one unit |
| With `Shift` | Orders 5 |
| With `Ctrl` | Orders 10 |
| With `Ctrl` and `Shift`, or a click on Repeat | Starts or ends the repeat order |

A unit that still needs research opens the research that unlocks it. The number keys belong to the open list. Control groups get them back when the list closes.

A batch is one command that places separate orders. Each pays its own full price when its production starts, and each can be cancelled on its own.

## Repeat orders

A factory repeats one kind of unit. When its queue is empty and the material for the next unit is in stock, the factory places a normal order at the normal price. Orders of the player always come first.

Without material the factory waits and holds nothing back, so no goods are lost and other consumers of the stock keep working. It goes on as soon as the goods arrive. The repeat ends when the player switches it off, chooses another unit for it, or cancels the order that the factory placed for itself.

The order is a player command (`PlayerUnitProductionOperation.SetRepeat`) and the state is a component (`RepeatOrder`). Saves and replays carry both. Computer opponents do not use repeat orders.

## The same groups elsewhere

- The [queue view](GlobalProductionOverview.md) filters by the same groups and skips groups without a factory.
- The [selection card](FormationMovementAndGroupOrders.md#current-selection-group-card) counts and filters the selected units by the same groups.

## Checks

`UnitMenuTests` renders the list with every unit of the game in English and German at 1280x720, 1920x1080 and 3440x1440, and fails when a text is cut or two parts overlap. `RepeatOrderTests` covers the price, waiting without material, cancelling, saving, restoring and replay.
