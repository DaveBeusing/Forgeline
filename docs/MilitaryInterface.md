# Military interface

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

The design rules for HUD, maps and menus. They describe the target of the milestone "Military interface"; until its issues are merged, the running game follows the [current visual language](CommandInterfaceVisualLanguage.md). Where both differ, new work follows this page.

<details>
<summary>On this page</summary>

- [Idea](#idea)
- [References](#references)
- [Grid and coverage](#grid-and-coverage)
- [Panels](#panels)
- [Soft keys and states](#soft-keys-and-states)
- [Colours](#colours)
- [Type and readouts](#type-and-readouts)
- [Map symbols](#map-symbols)
- [Warnings](#warnings)
- [Motion and sound](#motion-and-sound)
- [Pictures](#pictures)
- [Checks](#checks)

</details>

## Idea

The player sits in a command vehicle. Every surface is a page of the same rugged display: dark glass, thin lines, fixed places, keys along the edge. Four rules decide every doubt:

1. **Place before decoration.** The same kind of information is always at the same place. Nothing is drawn that carries no information.
2. **Colour is a statement.** Red, yellow, green and the colours of the sides always mean the same. There is no accent colour: the selected key is inverted, light with dark text.
3. **Never colour alone.** Every side has its own frame, every state its own mark.
4. **Say it to a player.** Short everyday words, complete sentences in explanations, no internal terms.

## References

References are for orientation and are linked, not copied. No picture, name, logo or emblem from them is part of the game or of this repository. Retrieved on 30 December 2026.

| Reference | Source, date | Licence note | What it teaches |
| :--- | :--- | :--- | :--- |
| [Colour display of a tank commander's targeting system](https://dvidshub.net/image/2810427/marine-corps-deliver-capability-trifecta-tank-commanders) | US Marine Corps, 2016 | Marked public domain, [conditions](https://www.dvidshub.net/about/copyright) | Picture in the middle, keys and data at the edge |
| [Soldiers with a worn map display](https://www.dvidshub.net/image/768046/nett-warrior-speeds-command-control-into-future) | US Army, 2012 | Marked public domain, same conditions | The map is the main surface and must work in passing |
| [Command post with projected situation picture](https://www.dvidshub.net/image/3036504/display-viewer-app) | US Army, 2016 | Marked public domain, same conditions | One situation picture for everybody, details beside it |
| [Standard vehicle computers](https://www.army.mil/article/109748/army_advances_standardized_tactical_computer) | US Army, 2013 | No licence stated, link only | One operating concept from 12 to 17 inches |
| [One display per crew seat](https://www.army.mil/article/151794/) | US Army, 2015 | No licence stated, link only | Pages on one display instead of many devices |
| [Command and control in the Puma](https://www.psm-spz.de/fileadmin/user_upload/broschueren/SPz_PUMA_Command_and_Controll_ENG.pdf) | Manufacturer, undated | Manufacturer's rights, link only | Menus by task, for example combat, with submenus |
| [Rugged vehicle display](https://hensoldt.net/products/avionics/xtremview-mfd) | Manufacturer, undated | Manufacturer's rights, link only | Row of function keys on the front frame |
| [Smart display after the British vehicle standard](https://cdn.leonardodrs.com/uploads/wp-content/uploads/2025/11/RSD-G-Datasheet_2025.pdf) | Manufacturer, 2025 | Manufacturer's rights, link only | Same key layout from 10 to 18 inches |
| [Displays on the battlefield, overview](https://euro-sd.com/2023/11/articles/34958/displays-digital-visualisation-of-the-battlefield/) | European Security & Defence, 2023 | Publisher's rights, link only | Frame keys for gloves, readable in sunlight |
| [Notes on an open vehicle interface](https://astute-systems.github.io/ldm/guides/gva-hmi/) | Astute Systems, undated | See the licence page of the project, link only | Eight function areas, status bar, warning, caution, advisory |
| [Team awareness kit](https://en.wikipedia.org/wiki/Android_Team_Awareness_Kit) | Wikipedia | Text CC BY-SA, pictures not used | Shared map with standard symbols |
| [MIL-STD-1472F](https://denix.osd.mil/soh/references/military-standards/mil-std-1472f-human-engineering) | US Department of Defense, 1999 | Approved for public release | Meaning of colours, flash rates, character size |
| [MIL-STD-2525D](https://www.jcs.mil/Portals/36/Documents/Doctrine/Other_Pubs/ms_2525d.pdf) | US Department of Defense, 2014 | Approved for public release | Frames by side, dashed frame for uncertain |

The first three pictures were evaluated through their published descriptions, not pixel by pixel.

## Grid and coverage

All sizes are given for 1920 × 1080 and grow with the interface scale.

| Rule | Value |
| :--- | :--- |
| Outer margin, gap between panels | 16 |
| Status strip | full width, 52 high |
| Page keys | left edge, 176 × 36 each |
| Warnings | upper right, 380 wide |
| Map | lower right, 280 wide |
| Selected unit or building | bottom centre, 780 × 154 |
| Groups | lower left, 440 wide |
| Covered part of the picture | at most 22 % at 1920 × 1080, without an open page |

The middle of the picture stays free. A panel that opens on demand uses the left side and does not move the others.

## Panels

- Hard edges. The upper right and lower left corners are cut by 14 pixels, the other two carry a bright corner mark of 22 pixels.
- One line of 1 pixel in `line`, corner marks of 2 pixels in `edge`. No shadows, gloss, screws, scratches or rust.
- Title bar of 31 pixels: identifier in a frame, name, page or state on the right. Identifiers have at most three letters and are the same in both languages.
- Values sit in divided fields with a caption above. Fields share their lines, so a panel reads like a form.
- Text stands on calm surfaces with at least 90 % opacity. A light screen effect may lie on the frame, never behind text smaller than 20 pixels, and can be switched off.
- Bars have ticks every tenth part and a yellow mark at the limit. They show the value beside them, never alone.

## Soft keys and states

A soft key belongs to an edge. A short tick on that side shows it: left in the page keys, below in the order row. The key name stands in a small frame.

| State | Mark | Field |
| :--- | :--- | :--- |
| Ready | none on keys, green disc in lists | raised |
| Active | triangle | inverted |
| Waiting | yellow clock | raised |
| Blocked | barred ring | darkened, hatched where the size of the key is fixed, with the reason in the tooltip |
| Failed | red cross | raised |

Pointer contact lightens the frame, keyboard focus adds a light frame of 2 pixels.

## Colours

The values live in [tokens.json](military-interface/tokens.json). They follow the meanings of MIL-STD-1472F: red for failure and danger, yellow for marginal and delayed, green for ready, white for neutral.

| Name | Value | Use |
| :--- | :--- | :--- |
| `glass`, `panel`, `raised` | `#0A0E10`, `#0E1417`, `#192226` | Background, panel, key |
| `line`, `edge` | `#46555A`, `#8A9C9F` | Dividing lines, marks and ticks |
| `text`, `textSecondary`, `textBlocked` | `#E9EFEC`, `#AAB8B7`, `#7F8E90` | Text and active key, captions, blocked |
| `own` | `#78C8EA` | Own side |
| `enemy` | `#FF7565` | Enemy |
| `neutral` | `#9FD8A0` | Neutral |
| `unknown` | `#F0D45A` | Unknown |
| `ready`, `caution`, `warning` | `#74CF8B`, `#F4C531`, `#FF5647` | States |

Text stays white or grey. The colour sits in the mark beside it, so it never has to carry small letters. The amber of the brand appears in the brand mark only.

## Type and readouts

[B612](https://fonts.google.com/specimen/B612) is the first choice. It was drawn for aircraft cockpits, contains all letters for English and German, and its digits all have the same width, also in the proportional cut.

| Use | Cut | Size |
| :--- | :--- | ---: |
| Smallest text, captions, units | B612, B612 Mono | 14 |
| Text and keys | B612 | 16 |
| Values in fields | B612 Bold | 18 |
| Status strip | B612 Bold | 20 |
| Page title | B612 Bold | 30 |
| Identifiers, coordinates, key names, ages | B612 Mono | 14 |

**Why 14.** MIL-STD-1472F asks for characters of at least 4.6 mrad. At 60 cm from a 24-inch screen in 1080p that is 10 pixels of letter height, which B612 reaches at 14 pixels.

- Numbers use the proportional cut, because the fixed cut tears `17,840` apart at the comma.
- Unit behind the value, smaller and grey: `108 l`. Thousands and decimals follow the language: `17,840` and `0.24`, `17.840` and `0,24`.
- Leading zeros only in clocks and in columns that are compared: `00:42:17`, `06` against `04`.
- Grid squares are letter and number, column first: `E5`.

## Map symbols

Frames follow the public standard, filled with the colour of the side and with a dark sign inside. They stay recognizable at 24 pixels.

| Side | Frame |
| :--- | :--- |
| Own | Rectangle |
| Enemy | Diamond |
| Neutral | Square |
| Unknown | Clover |

Old and uncertain reports are not filled, and their frame is broken. Their age stands beside them. Dots above the frame give the size of a group, the bar below its strength. A symbol never shows more than the player's side knows.

[Table of all symbols](evidence/map-symbols/table.png). They are drawn by `build/Author-MapSymbols.py`; afterwards `build/Author-UiAtlas.py` packs them. `MapSymbolCatalog` assigns a sign to every unit and building type.

A new type needs a line there, otherwise `MapSymbolTests` fails. Signs for machine gun, anti-tank, mortar, marksman, medic, light tank, infantry carrier, air defence, helicopter, aircraft and drone are ready. A new sign needs a drawing in the script, an entry in `RtsUiIcon` in the same order, a simple picture in `MapSymbolCatalog.Picture`, and its name in both `MapSymbolText` files.

| Members | Mark above the frame |
| ---: | :--- |
| 2 to 3 | two dots |
| 4 to 9 | three dots |
| 10 to 29 | one stroke |
| 30 to 89 | two strokes |
| 90 and more | three strokes |

## Warnings

| Level | Mark | Meaning | Behaviour |
| :--- | :--- | :--- | :--- |
| Warning | red square | Act now, or something is lost | On top, tinted field, flashes 3 times per second until acknowledged |
| Caution | yellow triangle | Something is slowed down | Steady |
| Advice | white ring | Good to know | Steady, leaves by itself |

Each entry names the problem in one line and the place in a second one. At most three are visible, the most important one first. Nothing flashes when reduced motion is on. The titles are 15 pixels high and smaller than the standard asks for warnings, because the picture must stay free; mark, field and sound make up for it.

The [command station](GraphicalBattlefieldHud.md#command-station), the [crew display](GraphicalBattlefieldHud.md#crew-display), the [marks and words for aiming](GraphicalBattlefieldHud.md#aiming), the [action ring and the hover card](GraphicalBattlefieldHud.md#action-ring-and-hover-card), the [situation map](GraphicalBattlefieldHud.md#situation-map) and the [warning panel](ActionableAlertsAndStrategicMap.md#warning-panel) follow these rules in the game.

## Motion and sound

- No motion delays an input or lasts longer than 150 ms.
- Motion shows a cause: brackets close on a target, a page changes, a value jumps to its new state.
- Keys click dry and short. The three warning levels differ in rhythm, not only in pitch.
- Reduced motion removes all of it.

## Pictures

The pictures are drawings with invented values, laid over pictures of the game. They set the direction and are not screenshots.

| Screen | English | German |
| :--- | :--- | :--- |
| Battlefield without selection | [picture](military-interface/pictures/battlefield-en.jpg) | [picture](military-interface/pictures/battlefield-de.jpg) |
| Vehicle selected | [picture](military-interface/pictures/vehicle-en.jpg), [4K](military-interface/pictures/vehicle-en-4k.jpg) | [picture](military-interface/pictures/vehicle-de.jpg) |
| Building selected | [picture](military-interface/pictures/building-en.jpg) | [picture](military-interface/pictures/building-de.jpg) |
| Sight and fire | [picture](military-interface/pictures/sight-en.jpg) | [picture](military-interface/pictures/sight-de.jpg) |
| Strategic map | [picture](military-interface/pictures/map-en.jpg) | [picture](military-interface/pictures/map-de.jpg) |
| Main menu | [picture](military-interface/pictures/menu-en.jpg) | [picture](military-interface/pictures/menu-de.jpg) |
| New Game | [picture](military-interface/pictures/newgame-en.jpg) | [picture](military-interface/pictures/newgame-de.jpg) |
| Debrief | [picture](military-interface/pictures/debrief-en.jpg) | [picture](military-interface/pictures/debrief-de.jpg) |

![Vehicle selected](military-interface/pictures/vehicle-en.jpg)

![Strategic map](military-interface/pictures/map-en.jpg)

## Checks

```powershell
python build/Inspect-MilitaryInterfaceColors.py
node docs/military-interface/render.js <folder with the four B612 files> docs/military-interface/pictures docs/military-interface/backdrop.jpg
```

The first script checks every colour pair. Text needs a contrast of 4.5 : 1, marks need 3 : 1, and sides, states and warnings each need their own shape. It also simulates three forms of colour blindness and shades of grey and lists where the shape has to help. CI runs it.

The second one draws the pictures and fails if a text is smaller than 14 pixels or leaves its field, or if the HUD covers more than 22 % of the picture. It needs Playwright and the [B612 files](https://github.com/google/fonts/tree/main/ofl) under the SIL Open Font License. They become part of the game with the typeface issue.
