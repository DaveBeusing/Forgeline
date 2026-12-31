# Battlefield status readability

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

Owned unit status is copied at the completed-tick presentation boundary. The existing selection summary and combat-group member projection carry suppression, artillery mission status and an active resupply flag. Selection strength comes from UnitCombatReadiness. There is no separate maintenance statistic.

The capture rejects foreign, destroyed and stale-generation entities before reading operational facts. It carries no target, enemy type, position, stock or command reference. Multi-selection does not borrow an individual member's details. The existing intelligence contact, attack-location, sensor-range and selected-order paths retain their authority and visibility rules.

## Selection and hover

The contextual inspector shows copied strength when available, active Suppressed/Pinned state, active resupply and the artillery mission state. NoAmmo explains insufficient ammunition for a shot and asks for resupply; WaitingReload explains the current reload wait. An empty ammunition fraction without a NoAmmo mission is described as empty stock, without claiming a new firing validation result. Cancelled missions do not invent a cancellation cause. Fuel depletion describes mobility/supply and is never asserted to block artillery fire.

## Why a unit does not fire

`FireObstacleFinder` in the game rules explains why an armed unit cannot fire at a target. It follows target acquisition and firing, only reads, and gives the first reason in the order in which the player can help: target not identified, target gone, own side, no target, weapon without effect on this kind of target, fire rule, no ammunition, pinned, out of range, no line of fire, reloading. Before the own side identifies an enemy, the only answer is that it is not identified, even when it has already been destroyed.

The reason is copied for the selected units together with the rest of the tick. For a unit with an attack order it concerns the ordered target, otherwise the target that the weapon has chosen. Without any target only missing ammunition and being pinned are named. A reason must last for half a second before it is shown. The summary names the reason of most units and what helps:

- `NO LINE OF FIRE / GO AROUND THE OBSTACLE`
- `OUT OF RANGE / MOVE 40 M CLOSER`, or `OUT OF RANGE / IS MOVING CLOSER` for units that already pursue their target
- `TOO CLOSE / MOVE 15 M AWAY` for weapons with a minimum range
- `MISSILE LOST / SMOKE IN BETWEEN`, or [another reason](CombatOrdersAndReadiness.md#anti-tank-team), for 5 seconds after a guided missile missed
- `LOCKING ON / LET IT STAND STILL` and `TARGET FLIES TOO HIGH / WAIT UNTIL IT COMES LOWER` for [seeking missiles](CombatOrdersAndReadiness.md#air-defence-team)
- `ITS RADAR IS OFF / SWITCH IT ON` and `OTHERS ALREADY FIRE AT IT / ORDER IT TO ATTACK` for the [Air-Defence Launcher](CombatOrdersAndReadiness.md#air-defence-launcher)
- `3 OF 8: NO LINE OF FIRE / GO AROUND THE OBSTACLE` for groups

It appears below the order above the unit and on the card of the selection. While the pointer rests on an identified enemy, the card at the pointer says the same before the click: what would keep the selection from firing at this enemy. Artillery with fire missions keeps its own status. Squads that fight inside a building have no reason, because they do not use their weapon state there.

The texts live in `FireObstacleText.resx` and `FireObstacleText.de.resx`. They follow the language of Windows, like the settings texts. The longest one fits in one line at an interface scale of 200 %.

Selections of more than 32 units are examined over several ticks. One examination with its line of fire takes about 3 µs in software, so that a tick spends at most 0.2 ms on it. `FireObstacleTests` and `FireStatusTests` cover the reasons, the texts in both languages, groups, the delay and the silence about hidden enemies.

![Two tanks are ordered to fire at an enemy behind a house](evidence/fire-reasons/no-line-of-fire.jpg)

## Battlefield markers

Selected owned units receive an objective/status marker. Supply and All also enable unselected low/critical supply and active suppression markers through the minimap selector. Overlays Off removes unselected status detail. No new settings or simulation commands are introduced.

Priority is selection, Pinned, Unsupplied, Critical, Suppressed, Low Supply. Each update examines at most the first 4,096 published render instances once, using six stable priority buckets. Selection membership retains at most 4,096 identities. A disabled unselected overlay returns before that scan. Projection reuses one camera matrix per frame. Membership uses the existing copied group lookup. Tactical views admit at most 64 markers and eight labels. Camera distance 600 and above admits at most 32 smaller markers and four labels. Occupied screen rectangles suppress overlapping labels/markers. Retained fixed scratch arrays are cleared each frame; no history or unbounded queue grows.

Stable symbols retain meaning after the label budget is exhausted: P pinned, S suppressed, ! critical/empty supply, L low supply and > active objective. A selected unit that does not fire shows its reason instead: R out of range, X no line of fire or a weapon without effect, ? not identified, H holds fire by order, ! no ammunition. Opaque dark backing, explicit labels and symbols supplement tint. Existing friendly/contact/attack shapes remain distinct. Markers draw above the battlefield and behind normal HUD surfaces inside the viewport safe area; there are no permanent new terrain lines.

The marker pass requires matching presentation/group session and tick, an active nonterminal player snapshot, an owned visible render instance and an authorized copied member. Replacing the session, losing visibility, clearing selection or changing the overlay recomputes the frame without retained markers.

## Qualification

Regression coverage lives in BattlefieldStatusOverlayTests and BattlefieldStatusNativeTests. It covers foreign and recycled identities, copied artillery causes, dense formation priority, tactical/strategic views, toggle and stale-session rejection, warm allocation, native pixel repeatability and absent private-state paint. Native fixtures isolate HUD geometry on a dark background; they do not establish live battle or sustained GPU performance acceptance.

Executed checks, raw CPU measurements, native images and current limitations are recorded in [qualification](qualification/battlefield-status/README.md).
