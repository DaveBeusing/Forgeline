# Unit Duels

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

Every unit fights every other unit in groups that cost the same. The result is a table of who beats whom. It is the base for decisions about prices and strengths, and it does not change any of them.

- [Run it](#run-it)
- [How a battle works](#how-a-battle-works)
- [Read the table](#read-the-table)
- [The own task of each unit](#the-own-task-of-each-unit)
- [What it does not show](#what-it-does-not-show)
- [All units in one picture](#all-units-in-one-picture)

The latest full table is [below the evidence](evidence/unit-duels/unit-duels.md), together with a [file for a spreadsheet](evidence/unit-duels/unit-duels.csv).

## Run it

    dotnet run --project src/ForgeLine.Headless --configuration Release -- --unit-duels artifacts/unit-duels

| Option | Meaning |
|---|---|
| `--duel-seeds <n>` | How often each battle is repeated from another direction. The default is 2 |
| `--duel-units <a,b,...>` | Only these units, for example `rifle_squad,recon_team` |
| `--duel-workers <n>` | How many battles run at the same time. The default is the number of processors |

With 15 units and 3 seeds there are 4,464 battles. They take about four minutes on four cores. The same seeds always give the same table, no matter how many battles run at the same time.

Write a new table after every change to a cost, a weapon or armor, and after every new unit. The game contains the file `unit-duels.csv`: the computer opponent reads there which unit answers the enemies that it knows ([special units](SkirmishOpponent.md#special-units)).

## How a battle works

- **Cost:** the sum of the raw materials. One unit of steel, fuel or electronics takes one unit of raw material, and one unit of ammunition takes 0.8. The groups are the smallest ones that cost nearly the same, with up to 16 units each.
- **Match:** every battle is a match of its own on Split Basin, with the normal rules, commands and sight. Nobody drives away to fetch supplies, and every unit fires at will.
- **Attack:** one side attacks and the other one waits. Each unit does both equally often.
- **Artillery and mortars** fire only on orders. They get orders against the nearest enemy that their own side sees.
- **End:** a side has no units left, nobody was hurt for 60 seconds, or 150 seconds are over. If both sides are left, the one with clearly more wins, which means at least 25 % of its group. Otherwise it is a draw.

| Place | Ground |
|---|---|
| Open | The most even field of the map |
| Cover | The same field, with cover for infantry around the defender |
| Wood | The same field, with a wood around the defender that hides everything beyond 32 m |
| Village | The largest village of the map |

Each place has battles that start 80 m and 250 m apart.

## Read the table

A unit beats another one when it wins at least 55 % of their battles. An empty field means that neither of them has a weapon for the other. Two lists stand out:

- **Units that nothing beats at equal cost** need a counter.
- **Armed units that beat no other armed unit** are too expensive, too weak, or have another job, such as artillery.

The section "Overall" shows the mean share of wins of each unit and who beats it. Units without a weapon do not count as opponents, and neither does a team that can only shoot at aircraft. No unit should win more than 70 %, and every unit should have at least two others that beat it, one of them perhaps only on some kinds of ground.

## The own task of each unit

Nobody has to win against everything, but every unit has to be worth its price for the job it is made for. This means at least 30 % of its battles at equal cost. The test `UnitTaskTests` reads the latest table and checks it, together with the limit of 70 % against all units and at least one unit that beats each of them.

| Unit | Task | Wins |
|---|---|---:|
| Rifle Squad | infantry | 88 % |
| Machine Gun Team | infantry | 67 % |
| Assault Squad | infantry, from 80 m | 88 % |
| Marksman Team | infantry, from 250 m | 80 % |
| Mortar Team | infantry, from 250 m | 35 % |
| Mobile Artillery | infantry, from 250 m | 57 % |
| Infantry Fighting Vehicle | infantry | 89 % |
| Armoured Carrier | infantry | 95 % |
| Scout Vehicle | light vehicles | 95 % |
| Patrol Vehicle | light vehicles | 75 % |
| Light Tank | light vehicles | 100 % |
| Anti-Tank Team | armoured vehicles | 72 % |
| Missile Carrier | armoured vehicles, from 250 m | 49 % |
| Drone Team | armoured vehicles, from 250 m | 33 % |
| Main Battle Tank | armoured vehicles | 95 % |
| Assault Tank | armoured vehicles | 62 % |

Mortars and artillery are weak here because in a wood they never see a target in time. Engineers, medics, recon teams, trucks, jammers, air defence and aircraft have tasks that no duel on the ground shows. Their own tests cover them.

## What it does not show

Drones that start from another unit have no price of their own. They fight as part of that unit and get no rows.

A group of one kind is not an army. Units that help others look weak here: engineers, medics, recon teams, marksmen and trucks. Artillery normally stands far behind the front, but here it stands close to it. Nobody hides, goes around the enemy or uses smoke on purpose.

## All units in one picture

The reference scene `UnitGallery` shows every unit side by side at the same scale, with its wreck behind it. New units appear on their own. It is easiest to look at with a camera angle of 180 degrees. Captures at the three zoom levels show the detail levels of the models.

![All units with their wrecks](evidence/unit-duels/gallery.jpg)
