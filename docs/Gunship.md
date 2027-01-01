# Gunship

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

The gunship is fast fire support that stops tanks where air defence is missing, and dies quickly where it is not. The rules are in `Gunships.cs`.

![A gunship fires a missile at tanks](evidence/gunship/hover.jpg)

| | |
| --- | --- |
| Built in | Helipad, after the research `Air Assault` |
| Price | 380 Steel, 250 Electronics, 130 Fuel, 130 Ammunition: about 2.2 battle tanks |
| Strength | 340 health, armour against rifles and machine guns, 38 m/s, 6 flares |

## Weapons

| Weapon | Shots | Range | Made for |
| --- | ---: | ---: | --- |
| Guided missiles | 8 | 420 m | Tanks, vehicles and buildings |
| Rockets | 24 | 240 m | Groups of soldiers and vehicles |
| Nose gun | 300 | 200 m | Soldiers and light vehicles, with a small chance also drones and helicopters |

All of them are loaded on a pad only. The missiles and the rockets need the nose in the direction of the target, the gun turns.

## Orders

Choose the weapon and the kind of attack in the combat ring.

| Order | What happens |
| --- | --- |
| `CREW CHOOSES THE WEAPON` | The default. The crew saves the missiles for armour and buildings. |
| `MISSILES ONLY`, `ROCKETS ONLY`, `NOSE GUN ONLY` | It fires nothing else and flies home when that weapon is empty. |
| `ATTACK FROM HOVER` | The default. It stands low, rises for up to two missiles, sinks and waits 5 seconds behind cover. |
| `ATTACK IN RUNS` | After an attack order it flies across the target, fires its rockets on the way, turns and comes back. |

![A gunship fires rockets in a run](evidence/gunship/run.jpg)

- **Behind a hill** it is visible to the enemy only while it rises.
- **Smoke** between it and the target stops the attack until it is gone. It does not fly into the smoke.
- **An attack move** stops in the reach of its weapon until nothing is left that it can hit. It waits until the smoke of a target is gone. Then it flies on.
- **Move orders** come first. On the way it fires at what it can hit.

## Air defence

It stays 15 m outside the reach of air defence that the own side has seen in the last minute, and leaves the area when it learns of a new one. An attack order against air defence itself overrules this. Then it goes in.

Air defence that nobody has seen hits it without warning. Send a scout first.

## Back to the pad

Without missiles, or without the weapon that the player chose, it flies to a free [pad](AirMovement.md) on its own. It is ready again after about 8 seconds there, because soldiers on the pad load all weapons at the same time.

## Numbers

| Fight | Result |
| --- | --- |
| Two gunships attack four battle tanks | All four tanks lost, no gunship lost |
| The same with a flak tank and an air-defence team among the tanks | No tank lost, one gunship shot down, the other one flees |

`GunshipTests` checks both fights, the hill, the pad and the run.

The computer opponents use it against breakthroughs and vehicles: [Attacks from the air](SkirmishOpponent.md#attacks-from-the-air).

## Saves and replays

The settings are command kind 28. `ARunSurvivesSaveAndReplay` compares a match with its save and its replay in the middle of a run.

The reference scenes `GunshipHover` and `GunshipRun` show the pictures above.
