# Adding units

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

A unit is one definition for the rules and one description for the picture, the sound and the interface. This page leads from the first line to a unit that players can build. Tests name whatever is missing.

<details>
<summary>On this page</summary>

- [The units and their roles](#the-units-and-their-roles)
- [1. Define the rules](#1-define-the-rules)
- [2. Make the model and the icon](#2-make-the-model-and-the-icon)
- [3. Describe the picture, the sound and the name](#3-describe-the-picture-the-sound-and-the-name)
- [4. Update what depends on the content](#4-update-what-depends-on-the-content)
- [5. Check it](#5-check-it)
- [What still names units](#what-still-names-units)

</details>

## The units and their roles

Rules ask for a role and never for a fixed ID. A new unit takes part in every rule of its roles.

| Unit | Roles | What the rules take from them |
| --- | --- | --- |
| Rifle Squad | Infantry, line infantry | Builds and repairs field defences, joins assaults |
| Combat Engineer | Infantry, engineer | Clears obstacles, repairs bridges, builds faster, fights better at close range |
| Machine Gun Team | Infantry, support weapon | Its crew stays at one weapon |
| Anti-Tank Team | Infantry, support weapon | Its crew stays at one weapon |
| Mortar Team | Infantry, support weapon | Its crew stays at one weapon |
| Field Medic | Infantry, medic | Follows and treats squads |
| Recon Team | Infantry, scout, observer | Counts for the first reconnaissance |
| Marksman Team | Infantry, marksman | None. What it prefers to shoot at belongs to its weapon |
| Air-Defence Team | Infantry, seeking missiles | None. How its missiles lock on and turn belongs to its weapon (`WeaponDefinition.Seeker`) |
| Assault Squad | Infantry, line infantry, close assault | Holds ground, enters buildings and builds like riflemen |
| Recon Drone | Drone, scout | A recon team starts it. It does not count as a combat unit |
| Drone Team | Infantry, support weapon | Its crew stays at one weapon |
| Attack Drone | Drone | A drone team starts it. It does not count as a combat unit |
| Transport Helicopter | Helicopter | Lands on pads, takes the orders of [air lifts](AirLift.md) |
| Gunship | Helicopter | Lands on pads and flies [its own attacks](Gunship.md) (`UnitDefinition.Arms`) |
| Fighter | Aircraft | Uses the airfield and [fights in the air](Fighter.md) (`UnitDefinition.Fighter`) |
| Ground-Attack Aircraft | Aircraft | Uses the airfield and drops [loads](GroundAttackAircraft.md) (`UnitDefinition.Loads`) |
| Jamming Vehicle | Jammer | Breaks radio links around it |
| Scout Vehicle | Scout | Counts for the first reconnaissance |
| Patrol Vehicle | Troop carrier, raider | |
| Main Battle Tank | Battle tank | Counts for the first tank |
| Mobile Artillery | Artillery | Shows its aim while a fire mission runs |
| Infantry Fighting Vehicle | Troop carrier | |
| Flak Tank | Air defence | |
| Air-Defence Launcher | Air defence, seeking missiles | None. Its radar (`LauncherRadarSetup`) belongs to the definition, and that it shares targets to its weapon (`WeaponDefinition.SharesTargets`) |
| Cargo Truck | Cargo truck | Uses the routes of the logistics network |
| Armoured Carrier | Troop carrier | |
| Missile Carrier | Tank hunter | |
| Light Tank | Battle tank, raider | Counts for the first tank |
| Assault Tank | Battle tank, breacher | Counts for the first tank |
| Troop Truck | Troop carrier, troop truck | Is offered to every group nearby and brings squads from a barracks to a rally point far away |
| Supply Truck | Supply truck | Uses the routes of the logistics network and supplies units |

All infantry can enter buildings, needs treatment instead of repairs and is drawn as single soldiers. Roles that have no rule here are there for the computer opponent. They are the tasks for which it [orders units](SkirmishOpponent.md#special-units): observer, tank hunter, close assault, raider, troop truck, marksman and breacher.

## 1. Define the rules

1. Add an ID to `UnitIds`, and IDs for a new weapon or armor to `DirectorateContent.WeaponIds` and `ArmorIds`. IDs are never used again, because saved matches contain them.
2. Add a method such as `CreateFlakTank` to `DirectorateContent` and list it in `CreateUnitCatalog`. Set `Roles`, and `Soldiers` for infantry. A definition whose roles do not fit its values is rejected at the start.
3. Give the unit a place in the faction in `CreateFactionDefinition`, with the tier in which the production menu shows it. `RequiredTechnologyCapability` decides which research it needs.

Abilities follow from values. A unit with `PassengerCapacity` carries squads, `PassengerFire` lets them fire out of it, one with `OffRoadSlowdown` is slower beside roads, one with `SmokeCharges` launches smoke, one with `Setup` sets up its weapon, one with `StillDetectionFactor` hides while it stands still, one with `DrivingFire` fires while it drives and takes the order to hunt, one with `SecondWeaponId` fires a machine gun on its own, one with `HasMineRoller` opens mines, wire and walls, one with `RepairFactor` takes longer to repair, one with `Observation` sees far ahead and may mark targets, one with `Assault` storms buildings, throws grenades and sets charges, one with `Flight` flies, and one with `LaunchedDrone` starts a unit that has a `Link`. One with `Jammer` breaks the links of drones around it, and one with `LauncherRadar` can only fire while its radar works.

A role is worth a new entry in `UnitRole` when a rule needs it. Do not compare IDs. An architecture test fails for each comparison outside the definitions.

## 2. Make the model and the icon

1. Vehicles are written as a kit in `assets/source/units/directorate/authoring/`. `build/Author-CombatSupportUnits.py --family <name> --update-metadata` turns it into the model with its three levels of detail and the damaged states. [Unit production](CombatSupportUnitProduction.md) explains the kit, and [Directorate unit assets](DirectorateUnitAssets.md) the sockets. `build/Author-VehicleWrecks.py --family <name> --update-metadata` then builds the burnt-out shell and, for a vehicle with a turret, the other wrecks; add the family to its list first. Aircraft and drones get their wreck from the kit.
2. Infantry shares the body, the material and the map symbol of the rifle squad. Only the model and its poses are new.
3. A new icon is drawn in `build/Author-DirectorateUiArtwork.py`. `--add-role unit_role.<name> <member of RtsUiIcon>` adds it to the set, and `build/Author-UiAtlas.py` packs the atlas. `Symbol` in `UnitPresentations.cs` names the sign on the map. A unit without one carries the sign of its branch. The portrait needs a capture on real graphics hardware. Until then, list the unit under the exceptions of the artwork catalog.

## 3. Describe the picture, the sound and the name

Add one entry to `UnitPresentations.cs`. `Squad` and `Vehicle` derive the IDs of all assets from the name of the model. An entry holds:

- the icon, a name of at most six letters for narrow places, and the counter in the selection bar
- the sounds of the engine and the tint while a model is loading
- the distances for the simpler models and the size for clicks
- the pivot of the turret, how high the gun rises, whether the vehicle leaves marks of tracks, and how its hull moves
- for an aircraft, how heavy it hangs in the air and where its rotors sit
- the weapon that a crew on foot carries

The interface is in English only, so a unit has one name, its `DisplayName`.

## 4. Update what depends on the content

New units, weapons and armor change the identity of the game content. Update the checksums in `ScenarioRegistry.cs`, in the four maps under `assets/maps/runtime` with their `.sha256` files, in `SplitBasinBattlefield.md` and `DeveloperPresets.md`, and in the fixtures of the tests. Roles and the number of soldiers are not part of the identity.

Add the unit to the table on this page.

## 5. Check it

- `UnitCompletenessTests` names everything that a unit lacks, down to the missing asset.
- `DirectorateContentTests` checks references between definitions and the production menus.
- `UnitRolesTests` builds, saves and destroys a unit that exists only in the test. It shows that a definition alone is enough for the rules.
- Look at the unit in the game by day and at night, as an enemy, damaged and destroyed.
- [Unit duels](UnitDuels.md) show whom it beats at equal cost. Write a new table, and look at the unit in the reference scene `UnitGallery`.

## What still names units

- Lessons, the start base, the report of a match and staged pictures want one particular unit, so they name it.
- The main force of the computer opponent is a fixed list: Rifle Squad, Main Battle Tank, Mobile Artillery, scout, trucks and the first support teams. All other units need the role of a task and a row in the table of the duels, then it builds them.
