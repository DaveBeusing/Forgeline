# Unit list in the main menu

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

Choose Units in the main menu to look at every unit of the game without a match: its model, its values, what it is good and weak against, and what it needs.

![The gunship in the list](evidence/unit-library/gunship.jpg)

[The same page in German](evidence/unit-library/german.jpg)

## What the page shows

| Part | Content |
| --- | --- |
| Rows | Every unit with its group, in the order of the [unit menu](UnitMenu.md) |
| Model | The model of the match in one color. It turns, or stands still when the setting for calm pages is on |
| Panel | Task, range, front armour, speed, health, strengths, weaknesses, factory, research, build time and price |

Nothing on the page is written by hand for one unit. Rows, values, factory and research come from the content of the game, and strengths and weaknesses from the [measured battles](UnitDuels.md). Nobody measured battles between the air and the ground, so air defence counts as good against the aircraft that its weapon can reach, and everything that flies counts as weak against air defence. A drone names the team that brings it in place of a factory.

| Input | Effect |
| --- | --- |
| Up, Down, mouse wheel, or a click on a row | Another unit |
| Left, Right | The first unit of the group before or after |
| Escape, or a click on Back | The main menu |

In a narrow window the model stands at the top of the panel. Without room for the panel, a line under the keys names the values.

## How the model is drawn

The menu has no scene, so `UnitModelPicture` reads the middle level of detail of the unit and its turret, projects the triangles on the processor, sorts them from back to front and draws them with the flat color pipeline of the menu. The size fits a whole turn, so it stays the same while the model turns. Reading happens away from the render thread, and the place stays empty until the model is there.

## Checks

`UnitLibraryTests` describes every unit in English and German and fails when a unit has no factory or team, or when a name for its research is missing. It also turns a model and checks that it stays in its place. `UnitLibraryModelTests` covers the way from the menu and back, keys, pointer, and the places in every window size.
