# Combat Orders, Tactical Behavior, and Readiness

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

<details>
<summary>On this page</summary>

- [Purpose](#purpose)
- [Combat Orders](#combat-orders)
- [Bounded unit order sequences and patrol](#bounded-unit-order-sequences-and-patrol)
  - [Completion, priorities and formation](#completion-priorities-and-formation)
  - [Intelligence, observation and recovery](#intelligence-observation-and-recovery)
- [Phase Ownership](#phase-ownership)
- [Attack](#attack)
- [AttackMove](#attackmove)
- [Stop and Hold Position](#stop-and-hold-position)
- [Retreat / Disengage](#retreat--disengage)
- [Protect](#protect)
- [Fire Policy](#fire-policy)
- [Flak Tank](#flak-tank)
- [Air-Defence Launcher](#air-defence-launcher)
- [Combat Groups and Target Assignment](#combat-groups-and-target-assignment)
- [Pursuit Leash](#pursuit-leash)
- [Automatic Resupply](#automatic-resupply)
- [Unit Readiness](#unit-readiness)
- [Group Readiness](#group-readiness)
- [Suppression and Recovery](#suppression-and-recovery)
  - [Machine Gun Team](#machine-gun-team)
  - [Anti-Tank Team](#anti-tank-team)
  - [Mortar Team](#mortar-team)
  - [Recon Team](#recon-team)
  - [Marksman Team](#marksman-team)
  - [Air-Defence Team](#air-defence-team)
  - [Assault Squad](#assault-squad)
  - [Infantry Fighting Vehicle](#infantry-fighting-vehicle)
  - [Patrol Vehicle](#patrol-vehicle)
  - [Troop Truck](#troop-truck)
  - [Armoured Carrier](#armoured-carrier)
  - [Missile Carrier](#missile-carrier)
  - [Light Tank](#light-tank)
  - [Assault Tank](#assault-tank)
  - [Smoke](#smoke)
  - [Treatment and New Soldiers](#treatment-and-new-soldiers)
- [Read Models and Diagnostics](#read-models-and-diagnostics)
- [Tactical Test Opponent](#tactical-test-opponent)
- [Development Battle](#development-battle)
- [Correctness Coverage](#correctness-coverage)
- [Performance Coverage](#performance-coverage)
- [Deferred Work](#deferred-work)
- [Human Player Tactical Controls](#human-player-tactical-controls)
- [Active-state recovery qualification](#active-state-recovery-qualification)
- [Explicit engagement policies](#explicit-engagement-policies)

</details>

## Purpose

Phase 5 connects player combat intent, movement and formations, battlefield intelligence, target acquisition, weapons, Fuel/Ammunition, battlefield resupply, destruction, and derived readiness into one authoritative fixed-tick battlefield loop.

Commands express intent. Simulation systems remain authoritative for navigation, sensing, firing, damage, supply transfer, and entity lifecycle.

## Combat Orders

The tactical command layer supports:

- `Attack`
- `AttackMove`
- `Stop`
- `HoldPosition`
- `Retreat`

Each accepted unit receives a `CombatOrderState`. Multi-unit orders may also create `CombatGroupIntent` and `CombatGroupMember` state for deterministic group coordination and aggregate readiness.

A later combat order replaces prior combat intent. New combat orders cancel an active `ResupplyOrder`; commands never create Fuel, Ammunition, targets, damage, or hidden knowledge directly.

## Bounded unit order sequences and patrol

Eligible living owned mobile combat/scout units can retain at most 16 movement or tactical entries per unit. At most 1,024 units have sequence state across the match; a single queue edit admits no more than 1,024 supplied identities. Invalid, duplicate, foreign, recycled or ineligible entities are rejected independently. Cargo Trucks, Supply Trucks and their cargo/loading orders remain under the existing logistics owners and cannot enter this queue.

The existing viewport interaction supports:

- Right click: the existing replacement Move; remove the unit's previous sequence.
- Shift + right click: append Move after the current order and retained entries.
- Resolve Attack or Attack Move targeting while holding Shift: append that tactical order.
- Ctrl + right click: replace with a two-waypoint patrol between the unit's actual current position and the chosen point.
- Ctrl + Shift + right click: append a waypoint to an already existing patrol cycle.
- Existing Stop or Hold: discard the sequence and apply the existing command. A normal replacement Attack, AttackMove, Retreat/recovery, or accepted manual fire mission also discards older queued intentions.

A patrol endpoint within two horizontal meters of its starting point is rejected. Shift-patrol without an existing patrol is rejected, and a finite entry cannot be appended after an endless patrol. Full queues and admission failures leave the existing sequence intact; normal command feedback reports rejected targets. A finite append compacts already consumed entries before checking its 16 retained-entry capacity. Cancellation of pending queue state through the command API leaves the current underlying order alone; Stop is the player action for stopping current tactical movement and clearing the sequence.

Queue acceptance means the intent was retained, not that a target has already been reached or a later attack applied. A rejected activation stops the sequence with a visible QUEUE REJECTED state. A blocked route retains its entry rather than being counted as complete or silently skipped. A user can replace/cancel it or use the ordinary recovery mechanisms.

### Completion, priorities and formation

Each unit advances at most one entry per fixed tick. Move requires the existing movement/formation intents to have finished and actual horizontal proximity within two meters of the destination. Attack/AttackMove requires the existing TacticalCombatState to report Complete. Unknown intelligence, combat engagement, failed navigation and an unfinished current Hold/fire mission do not become fictitious completion.

A finite append waits for the current movement/formation/combat/fire mission. Its current active formation remains authoritative until the formation owner releases it. Later queued legs execute per unit through the normal commands; they do not create new shared formations at each waypoint. A new manual multi-unit formation order follows the normal group path and replaces the affected units' sequences. This feature does not promise formation cohesion throughout a recurring patrol.

ResupplyOrder suspends queue progression. After actual service completion, an active queued leg is reissued through the existing command path; the queue cannot create resources, complete service or waive Fuel/Ammunition. Retreat and explicit replacement orders take precedence by clearing old queue state at normal command acceptance. Owner changes, destruction, loss of movement eligibility and stale entity generations retire the queue. A pending sequence does not own vehicle bay, convoy, loading or navigation-scheduler state.

Patrol retains one bounded waypoint array and cycles its cursor. Automatic legs execute existing single-unit commands on the simulation owner, without submitting additional recorded commands or creating repeated combat/formation groups. Only explicit player edits enter the replay command journal. A patrol does not produce an ever-growing waypoint list, per-cycle history or new strategic opponent behavior.

### Intelligence, observation and recovery

Queued Attack requires a currently identified target when the edit executes, then uses PlayerTacticalActionCommand again when activated. Lost identification or incompatible targets cannot grant hidden pursuit. Next-attack markers use current authorized intelligence contact positions only; no enemy transform is read by the queue projection.

The existing selected-order status includes current order, next kind, pending count, loop and suspended/blocked/rejected state. Current world segments retain their normal style; a pale amber segment shows the next permitted coordinate. The combined current/next connection cap remains 1,024, within the existing 8,192-line overlay budget. Missing target observations produce no invented marker.

Authoritative schema 14 includes the bounded queue array/cursor, ownership, active/wait/resume flags and status. Payload 11 adds typed queued-order edits; envelope 1 remains unchanged. Schema-13 and earlier authoritative checkpoints/replays are explicitly incompatible. A queued-order command in a payload older than 11 is rejected. Loading reconstructs the externally recorded edits and fixed-tick progress; automatic patrol legs are reproduced by the system rather than recorded repeatedly. Historical hashes are not rewritten.

Implementation is complete with manual acceptance outstanding. Tests are not created, changed, built or manually executed for this work, and no smoke/native/benchmark/qualification run or workflow dispatch/rerun is requested. Product compiler results are source-specific and do not establish functional acceptance. Manual review covers Shift appends through an existing formation, full queues, blocked routes, old/new unit generations, interrupted attacks, multiple patrol loops, supply interruption/resumption, manual replacement/Retreat, current/next markers and save/load/replay continuation.

See [bounded queued orders and patrol](adr/BoundedQueuedOrdersAndPatrol.md) for the ownership and persistence decision.

## Phase Ownership

```text
InputCommands
    combat commands create intent
        ↓
OrderProcessing
    QueuedOrderSystem (bounded deferred intent)
    TacticalOrderPreparationSystem
    InfantryCoverSystem (idle infantry under fire)
    CoverAdvanceSystem (infantry on an attack move)
        ↓
AiDecisions
    TacticalTestOpponentSystem
    AutomaticResupplyDecisionSystem
        ↓
NavigationRequests
    existing navigation / formation routing
        ↓
Movement
    existing GroundMovementSystem
        ↓
Sensors
    BattlefieldIntelligenceSystem
    TargetAcquisitionSystem
    TacticalCombatSystem
        ↓
Combat
    direct fire and artillery
        ↓
DamageResolution
        ↓
Supply
    BattlefieldSupplySystem
        ↓
EntityLifecycle
        ↓
SnapshotEvents
    CombatReadinessSystem
```

Registration order inside the same phase remains deterministic.

## Attack

`AttackCommand` requires an explicit target entity, but accepting the command does not grant knowledge of that entity.

`TacticalCombatSystem` first resolves the attacker's faction and verifies that the target is currently `Identified` for that faction before reading the target transform.

If the target is legitimate:

- inside weapon range and permitted by `FirePolicyState`: stop and engage;
- outside weapon range but inside the pursuit leash: issue a normal `MovementOrder` toward the current legitimate position;
- hidden by a [house](CoverAndVisualOcclusion.md#houses-rocks-and-buildings): drive to the place where the own side identified the target last, within the same leash;
- outside the pursuit leash: hold, unless the weapon reaches the target from where the unit stands;
- no longer identified: clear the exact target and wait for legitimate intelligence.

The pursuit anchor is the unit position when the order is accepted.

## AttackMove

`AttackMoveCommand` reuses the normal movement/formation pipeline.

Target discovery remains owned by `TargetAcquisitionSystem`, including faction checks, current intelligence, target class, range, Fire Policy, target priority, distance, and deterministic entity-ID ties.

When a legitimate target is acquired, `TacticalMovementConstraint` pauses Ground Movement without discarding the underlying route/group intent where practical. When the engagement ends, movement is re-enabled and the original destination resumes.

`GroundMovementStatus.TacticallyPaused` represents this state explicitly.

## Stop and Hold Position

`StopCombatCommand` clears movement/navigation intent and the current weapon target, disables automatic targeting, and prevents tactical movement.

`HoldPositionCommand` clears movement intent and anchors the unit. Target acquisition remains available according to Fire Policy, but movement remains disabled. V1 Hold Position therefore has a zero pursuit leash.

## Retreat / Disengage

`RetreatCommand` reuses `MoveEntitiesCommand`, hierarchical navigation, formation movement, and Ground Movement. It disables automatic combat targeting and clears the current target.

No teleport, speed bonus, Fuel exemption, or hidden route knowledge is granted.

`RetreatToRecovery` adds a command-owned recovery choice without adding a second movement implementation. The planner evaluates owned repair and supply providers in stable order, chooses the nearest provider that satisfies the selected force's support needs, resolves an approach point inside the provider radius, and submits the normal Retreat path in Column formation from the player action surface.

`RetreatRecoveryState` records the selected provider, whether it offers Repair, Supply, or both, the resolved destination, and the issue tick for diagnostics/read models. A replacement tactical order clears stale recovery intent.

If resupply temporarily takes precedence, the stored Retreat destination can resume afterward.

## Protect

`PROTECT` lets the selected units stay with an own unit and everybody who travels with it. Pick the unit in the world after the order (`K`, seventh page, or a key from the settings).

- The group is fixed with the order: the picked unit and its movement group or truck convoy. A unit that stands without an order brings its neighbors within 40 m, as long as they stand too. At most 64 units belong to a group.
- On the way a protecting unit drives to the same destination and keeps 22 m behind the last vehicle, the next one 12 m more. It hurries when it is late and drops back when it is too far forward, so it does not block the column. Farther away than 120 m it drives to the group first.
- When the group stops, the unit stops behind it and stays there. It follows the next order of the group on its own.
- If the picked unit is lost, the next member leads. The order ends when nobody is left, or with any other order.
- A supply trip interrupts it, and the unit returns to its group afterwards. The unit shoots by its [fire policy](#fire-policy) all the time.

Cargo and supply trucks can be protected but do not protect others. `ProtectSystem` runs with the order processing. The order is part of a move command, so replays and saves without it keep their exact text.

## Fire Policy

The tactical layer reuses the existing `FirePolicyState`:

- `HoldFire`: no target is permitted;
- `ReturnFire`: only the retaliation target is permitted;
- `FireAtWill`: valid targets may be engaged.

Combat intent does not bypass Fire Policy.

Two more policies are for weapons that reach the air. `AIR TARGETS ONLY` ignores the ground, so that ammunition is left for the next attack. `HOLD FOR AIR TARGETS` also stays silent until the target is within two thirds of the range, which hides the position longer and brings better hits. A fight that has begun goes on in the full range. Units whose weapon does not reach the air keep their old policy.

## Flak Tank

The Vehicle Factory builds the `Flak Tank` after Industrial Standardization. It drives with a column at 12.5 m/s, best with [`PROTECT`](#protect), and keeps drones and helicopters away from it.

![Two flak tanks next to battle tanks fire at test targets in the air by day](evidence/flak-tank/day.jpg)

![The same place at night](evidence/flak-tank/night.jpg)

| Rule | Value |
| --- | ---: |
| Range against the air / the ground | 350 m / 200 m |
| Guns turn | 86° per second |
| Shells burst | hit every enemy in flight within 7 m, a third as strong at the edge |
| Search radar | finds what flies within 500 m and identifies it within 400 m, sees nothing on the ground |
| Full load of ammunition | lasts for less than a minute of fire |

- As soon as something flies in range, the guns leave a target on the ground.
- One flak tank stops six attack drones that come from one direction, but not twelve. The same number from two sides keeps the guns turning, so many more of them get through.
- Against infantry and light vehicles the guns are useful. At equal cost battle tanks win clearly.
- The [Air-Defence Team](#air-defence-team) reaches 100 m farther with few missiles.
- The [Air-Defence Launcher](#air-defence-launcher) reaches much farther and higher, but only while it stands.
- The fixed [Air-Defence Position](BuildingPlacementAndConstruction.md#air-defence-position) protects what does not move.
- The Sensors overlay shows [how far known air defence reaches](RTSInformationLayer.md): the own one in green and the enemy's in red.

![The Sensors overlay with a red circle around an enemy flak tank and green ones around two own](evidence/flak-tank/reach.jpg)

## Air-Defence Launcher

A long truck with six large missiles for the air. It protects a wide area from what flies high, but it has to stand and its radar gives it away. The Vehicle Factory builds it after the research `Sensor Fusion` for 165 Steel, 125 Electronics, 95 Fuel and 120 Ammunition, which is 1.2 times a battle tank.

![An air-defence launcher that is set up next to trucks. Its tubes point up and its radar turns](evidence/air-defence-launcher/ready.jpg)

| | Value |
| --- | --- |
| Weapon | Seeking missiles, 100 to 900 m, up to 2000 m above the ground. 240 damage |
| Sets up | 5 seconds after every halt |
| Launcher turns | 52° per second |
| Locks on | 1 second before every missile, after it has turned |
| Next missile | after 2 more seconds |
| Ammunition | 6 missiles, then 10 seconds to load. A supply truck has to bring new ones |
| Radar | finds what flies within 1000 m and identifies it within 900 m, sees nothing on the ground |
| Health | 150, armor of a light vehicle |

- **Several launchers share the sky.** Each one takes a target of its own. When the missiles on the way are enough for a target, nobody fires at it any more. An order to attack ignores this.
- **The radar can be heard.** Aircraft of the other side get a contact without an identity from 1400 m, within a square of 40 m. Units on the ground hear nothing.
- **Switch it** with `RADAR ON` and `RADAR OFF` in the combat ring. Without its radar the launcher does not fire and nobody hears it, so a launcher can wait in silence until the aircraft are close.
- **A radar building with power** within 400 m lets it find targets half as far again. The missiles do not fly farther.
- After the launch the missile finds its way by itself, as with the [Air-Defence Team](#air-defence-team).
- **Weakness:** it has nothing against the ground and cannot fire while it drives. What flies closer than 100 m is the task of the [Flak Tank](#flak-tank).

![Two launchers fire at different targets](evidence/air-defence-launcher/launch.jpg)

`AirDefenceLauncherTests` checks these rules, also with 20 launchers against 60 targets. The computer opponents do not build it yet.

## Combat Groups and Target Assignment

A multi-unit tactical order creates a lightweight `CombatGroupIntent`. It does not replace the existing movement-group model: combat groups represent tactical intent/readiness, while movement groups own shared routing/formations.

For AttackMove and Hold Position groups, candidates are currently `Identified` enemies only. Per-member compatibility still requires weapon target-class support, range, and Fire Policy.

Assignments prefer:

1. the target group that the weapon prefers, if it has any;
2. fewest already assigned group members;
3. higher `TargetPriority`;
4. shorter range;
5. stable entity identity.

This avoids every compatible unit blindly selecting the same target while remaining deterministic.

## Pursuit Leash

Attack uses its acceptance position as the pursuit anchor and may chase only while the target's current legitimate position remains within the configured horizontal leash.

AttackMove uses its tactical leash to bound engagement behavior while retaining its advance destination.

Hold Position has no chase allowance.

## Automatic Resupply

`AutomaticResupplyPolicy` defines Fuel and Ammunition fraction thresholds.

`AutomaticResupplyDecisionSystem` does not transfer resources. It delegates to the shared `BattlefieldResupplyPlanner`, which chooses an enabled friendly provider deterministically and creates a real `ResupplyOrder` plus a normal `MovementOrder`.

Actual Fuel and Ammunition are transferred only by `BattlefieldSupplySystem` in the Supply phase.

The manual `ResupplyCommand` reuses the same planner so manual and automatic provider-selection semantics cannot diverge.

An active `ResupplyOrder` has priority in order preparation, individual tactical processing and combat-group coordination. The shared `ApplyResupplyPriority` rule clears the weapon target, allows tactical movement and retains `Resupplying`; other eligible group members continue fighting. Target acquisition cannot restore a fire target across the completed Sensors phase. Combat-group identity and the stored combat order remain intact.

Supply transfers remain in the later Supply phase. Partial transfer keeps the active supply order; completion can therefore be observed after the tactical state was last resolved, and normal tactical intent resumes on the next Sensors phase. AttackMove resumes its stored destination through normal navigation; Hold retains stationary intent. A replacement combat command owns the new intent and cancels the old supply order. Provider and enemy references retain full entity generations; recycled entities do not revive obsolete targets.

Regression coverage includes grouped/ungrouped low Fuel with full Ammunition, partial physical transfer, actual Combat-phase ammunition conservation, successful completion, provider destruction, replacement Hold and recycled target identities.

## Unit Readiness

`CombatReadinessSystem` derives `UnitCombatReadiness` during `SnapshotEvents`.

The unit read model contains normalized values for:

- Strength
- Health
- Fuel
- Ammunition
- Mobility
- Weapon Availability
- Supply Condition
- Combat Capability
- Overall Readiness

Health comes from `HealthState`. Fuel and Ammunition come from real `InventoryStore` quantities and capacities. Mobility reflects real movement capability and `SupplyMovementConstraint`. Weapon availability derives from usable direct-fire/artillery state and reload state. Supply Condition comes from the real supply model.

Readiness is derived observation, never an independent source of combat truth.

## Group Readiness

`CombatGroupReadiness` contains Strength, Health, Fuel, Ammunition, Mobility, Weapon Availability, Supply Condition, Combat Capability, Overall Readiness, surviving members, and initial members.

Strength is the surviving-member fraction relative to the group's original accepted size. Other dimensions aggregate surviving member readiness.

Destroyed entities therefore reduce group Strength naturally through the existing entity lifecycle rather than a parallel casualty counter.

## Suppression and Recovery

Infantry units carry `SuppressionProfile` and `SuppressionState`. Applied combat damage raises suppression from the actual damage fraction rather than from a separate hit pool.

- Normal infantry has no suppression movement constraint.
- Suppressed infantry remains mobile at reduced maximum speed.
- Pinned infantry cannot move or fire.
- Suppressed squads kneel, pinned squads lie flat. See [postures](InfantrySkinAssets.md#postures).
- Suppression decays on fixed simulation ticks and naturally returns through Suppressed to Normal when no further impacts arrive.

### Suppressive Fire

Shots of direct weapons also suppress enemy infantry they do not hit. The effect is strongest at the impact and falls evenly to zero at the radius. Infantry beside the last 15 m of the shot counts by its distance to that line. Vehicles, buildings and the shooter's own side are not affected.

| Weapon | Suppression per shot | Radius | Suppress Area |
| --- | --- | --- | --- |
| Rifle squad | 0.18 | 8 m | yes |
| Combat engineer carbine | 0.14 | 8 m | yes |
| Machine gun team | 0.12, up to 6.7 shots per second | 12 m | yes |
| Scout autocannon | 0.16 | 8 m | yes |
| Main battle cannon | 0.40 | 12 m | no |

Infantry is suppressed from 0.35 and pinned from 0.75, and loses 0.12 per second. The values are part of the weapon definitions and therefore of the content identity. Artillery keeps suppressing through its area damage only.

[Cover](CoverAndVisualOcclusion.md#infantry-cover-rule) reduces both paths once. A unit that is hit takes the stronger of the damage effect and the near-fire effect, not their sum.

Each impact searches the spatial index and checks at most 128 entities in stable identity order. At most 256 impacts per tick search; later impacts of the same tick only do damage. That bounds the work at 32,768 checks per tick.

### Suppress Area

`SuppressAreaCommand` orders units to keep firing into a circle of 10 m radius, whether or not they see an enemy there. It accepts units whose weapon hits at once, can hurt infantry and has a suppression value. The gateway reports `NoSuppressiveWeapon` if none of the selected units qualifies.

- A unit drives until the center is within range and terrain does not block the shot, then stops and fires. The shots spread evenly over the circle. The same unit and tick always choose the same point, so replays match.
- Every shot costs the weapon's normal ammunition. A unit that runs out ends the order and holds its position. A resupply trip that starts earlier interrupts the fire, and the unit returns to the area afterwards, as it does with attack orders.
- Shots into the area do no damage themselves, even if they land beside a unit. They only suppress.
- The unit does not pick other targets while it has the order. Any other order ends it. Hold Fire and Return Fire keep it from firing, as with every other order.
- Pinned units pause their fire.

The order is in the combat ring (`K`, third page) and can get a key in the settings. While aiming, a circle with short inward marks shows the area. It stays visible for selected units with the order, and their status reads `SUPPRESS AREA`. The minimap accepts the target as well. The computer opponents use the order against contacts without a name and against infantry that has just gone out of sight ([tools of the opponent](SkirmishOpponent.md#tools-of-the-opponent)).

![Aiming the area and the order after the click](evidence/suppressive-fire/aim-and-order.jpg)

#### Effect on match pacing

Computer against computer on Central Divide, validation profile, at most 80,000 ticks, before (0.1.566) and after suppressive fire:

| Seed | Result before and after | Damage before and after |
| --- | --- | ---: |
| 2026 | no winner | 9,218 |
| 2027 | player 1 wins at tick 45,877 | 3,405 |
| 2028 | player 1 wins at tick 63,939 | 8,568 |

All 50 recorded metrics are identical. A count of the first 40,000 ticks shows why: the opponents fire about 35 shots, some 10 of them hit infantry, and none lands near a second squad. These matches therefore say nothing about the balance of large infantry fights.

### Idle Infantry Takes Cover

Infantry without an order runs into free [cover](CoverAndVisualOcclusion.md#infantry-cover-rule) nearby when it comes under fire. `InfantryCoverSystem` decides this in the simulation, so players and computer opponents follow the same rule.

- A squad reacts to a hit or a near shot of the last 2 seconds if it stands in the open, is not pinned and has nothing to do. Stopped squads and squads whose attack or attack move is over count as idle.
- It takes the nearest free spot inside a cover area, at most 30 m from the place where the player left it. The way must be straight and passable. A spot more than 5 m closer to the fire is not used, because running at the shooter is worse than staying.
- Spots lie on a 6 m grid. A squad reserves its spot until it gets another order, so two squads never share one.
- Once in cover the squad stays there as long as it protects against the fire. If no spot is free it stays where it is and looks again after 5 seconds. It never moves farther than 30 m from the original place, however often it is shot at.
- Each trench segment has room for one squad at its centre. The other rules stay the same.
- Places [beside walls, wrecks, trees and in craters](CoverAndVisualOcclusion.md#cover-beside-walls-wrecks-trees-and-in-craters) count too, but only if the obstacle stands towards the fire. A squad in cover on the wrong side looks for a better place after 5 seconds.
- Hold Position, Retreat, Attack, an attack move under way, a move, a formation, a queue, a resupply trip and a bridge repair always win. Any newer order also ends a run that is under way.
- At most 32 squads search in one tick. The others follow in the next ticks.

The combat ring has two settings for it (`K`, fourth page): `USE COVER`, the default, and `HOLD EXACT POSITION`, which keeps a squad where it stands until the setting is changed back. The status of a selected squad reads `TAKING COVER` with a line to the spot, then `IDLE — TOOK COVER`, or `IDLE — HOLDS EXACT POSITION`.

![A squad is ordered out of cover and runs back on its own](evidence/infantry-cover/returns-to-cover.jpg)

In this test scene the selected squad gets a move order into the open (left). It counts as under fire there and runs back into cover (right).

### Advancing Under Fire

`CoverAdvanceSystem` leads infantry on an attack move while enemies are near. The player chooses how with three entries of the combat ring (`K`, fifth page). The setting stays until it is changed.

| Setting | What the squad does |
| --- | --- |
| `ADVANCE BALANCED` (default) | Stops for enemies. A squad in the open runs to cover up to 10 m away and fires from there. |
| `ADVANCE FAST` | Goes straight on and fires on the move. |
| `ADVANCE CAREFUL` | Like balanced, but runs up to 15 m for cover and lays smoke towards the fire when it is hit in the open and nobody in the group sees an enemy. Each squad does this at most every 45 seconds. |

- The formation stays together. Squads with a target fire, the others come up with the group.
- Cover must stand towards the enemy, reach him with the squad's weapon, be free, and lie at most 30 m from the shared route. A squad on its own gets such a route when it meets an enemy. The way must be straight and passable, so no stage starts a long search for a route.
- A squad that is nearly pinned on its way runs back to its last cover if that is closer than the next one. In cover it waits until it is calmer.
- After 60 seconds without getting on or having a target a squad goes straight on until its next order.
- At most 32 squads look for cover in one tick.
- Plain move orders, retreats and all other orders are not touched by the setting.

The status of a selected squad reads `RUNNING TO COVER` or `FALLING BACK TO COVER`, and its order line bends over that cover.

How much it helps, measured with 50 attacks of 8 squads over 300 m against 6 squads that hold a village from heavy cover: balanced loses 169 of 760 health points on average and fast 194, that is 13 % less. In a second series with other states of the match it was 5 % less, and careful lost 6 % less. The reason is that a squad in the open lasts only about 4 seconds under the fire of one other squad, and that a run of 10 m takes 1.5 of them. Splitting the group into halves that take turns was tried first and lost far more, because the halves met the enemy one after the other.

One tick with 200 squads that advance into a village held by 200 others takes 18.1 ms with balanced and 18.2 ms with fast (`CoverAdvanceBenchmarks`, 4 shared cores), so the difference is lost in the noise. A tick may take 50 ms.

### Infantry In Buildings

Select infantry and right click on a house. The outline and `ENTER 1/2` show which building it is and how many of its places are taken. The squads walk to the door on the street side and disappear inside. Shift adds the building to a queue. Other units of the selection stop in front of it.

| Building | Squads |
| --- | --- |
| Houses, shops, halls and barns | 1 to 6: one, and one more for every 300 m² of all floors together |
| Own Command Core, Barracks, Supply Depot, Storage Depot and Logistics Hub | 2 |
| Towers, silos, tanks, sheds and everything smaller than 60 m² | none |

- Walls keep off 60 % of direct fire. Cover beside the house does not add to that.
- The first squad takes the highest floor, the next ones the floors below it. From an upper floor a squad sees 20 % farther.
- Squads fire to all sides. They hold their place: they shoot at what they see but never run after it.
- A squad takes a quarter of the damage that the building takes. Guns that cannot hit infantry, such as the cannon of a tank, may fire at a building with enemies inside for this reason, also on their own and for computer opponents. The enemy has to be identified first.
- When a house collapses, every squad inside loses 60 % of its full strength. The survivors lie pinned next to the rubble.
- Any movement order makes a squad leave through the door. An order for another building leads it straight there.
- Enemies share a building only while they fight for it. Whoever comes to a full building, or to an occupied one without an order to storm it, stops at its door.
- Supply, repair and selection work as outside: the squad stays the same unit at a place inside the walls.

Above a building with known squads stands `SQUADS 1/2`, or `ENEMY SQUADS 1` as long as they are identified. Nothing shows enemies that nobody has seen. Soldiers stand at the windows of their floor, on the side of their target or spread over all sides. The first squad of a building with a flat roof kneels behind its edge. The generator of the settlement models writes the places of all windows to `windows.json`. Models without known windows, such as player buildings, show no soldiers, only the flashes of their shots.

![Squads at the windows and on the roof of an apartment block](evidence/occupied-buildings/apartment-block.jpg)

`GarrisonSystem` runs in the order phase before movement. The state is one component for the way to the door and one for the place inside. Capacity, floors and doors follow from the map.

### Storming A Building

A right click with infantry on a house with known enemies is an order to storm it. The badge shows the odds first, for example `ASSAULT EVEN 48 %, MAY BE MORE`. They come from 200 fights with the same rules, the selected squads and the enemies that the player has identified. `MAY BE MORE` means that the house has room for squads that nobody has seen. The outline is green from 65 % on, yellow in between and red up to 35 %.

1. Every squad takes the nearest door. Each house has one to the street and one on the opposite side. A door that the defenders fire out of counts as 60 m farther.
2. The squad gets its grenades ready at the door for 2 seconds. Until then any other order calls the assault off.
3. The grenades cost the defenders 10 health per attacking squad. Then they fight inside. Nobody takes orders or shoots out of the windows until it is over. As many attackers as the house has places fight at once. The others wait at the door and follow.
4. A squad that has lost three quarters of its health gives up. Attackers run out through the door they came through, defenders through the other one. After 22 seconds the weaker side gives up in any case. If the house collapses, everybody is thrown out.

Strength is health. Engineers count 70 %, defenders 30 % more, suppressed squads 60 % and pinned ones 35 % of it. What counts is the suppression at the start. Each side lands a burst in one of four seconds, so the smaller one keeps a chance. Share of assaults that succeed out of 500, with rifle squads in full health:

| Attackers : defenders | Ready defenders | Suppressed | Pinned |
| --- | ---: | ---: | ---: |
| 1 : 2 | 2 % | 6 % | 27 % |
| 2 : 3 | 11 % | 27 % | 71 % |
| 1 : 1 or 2 : 2 | 48 % | 78 % | 99 % |
| 3 : 2 | 88 % | 99 % | 100 % |
| 2 : 1 | 98 % | 100 % | 100 % |

During the fight the badge says `FIGHT INSIDE`, and grenades and shots flash out of the windows, but only while the player knows one of the squads inside. Player buildings, such as a Command Core, cannot be stormed.

![The odds of storming an apartment block with two known enemy squads on the roof and at the windows](evidence/building-assault/outlook.jpg)

The rules are in `CloseCombatRules`. `GarrisonSystem` runs them for the match.

### Machine Gun Team

A machine gun team stops an advance instead of winning a duel. Three soldiers with 80 health carry a belt-fed gun that reaches 220 m and suppresses everything within 12 m of a hit. The gun has to be set up first and then covers one direction only.

| State | What it does | Changes when |
| --- | --- | --- |
| Packed | The team moves and cannot fire | It stops: setting up begins |
| Setting up | 3 seconds, no fire. The gun points at the ordered or found target, otherwise ahead | Time is up: ready |
| Ready | Fires at targets within 45° to either side | It moves: packed at once |

- **Turning** the gun takes as long as setting it up. The team turns for an attack order, for [Suppress Area](#suppress-area), and when it is shot at from a direction the gun does not cover. It does not turn by itself towards an enemy that merely passes at its side.
- **Weakness:** a squad that comes from the side has 3 seconds without return fire. A squad that walks straight into the gun is pinned at about 140 m, before its rifles reach. `WeaponSetupTests` plays both approaches with 50 seeds.
- **Display:** the arc of a selected team shows on the ground. While the gun is being set up, the arc fills. `NOT SET UP` and `OUTSIDE ITS ARC` name the [reason](BattlefieldStatusReadability.md#why-a-unit-does-not-fire) when the team does not fire.
- **In buildings** a team fights like other infantry, with the same setup time.

A unit definition with a `Setup` has these rules. Time and angle are part of the content identity. The state is a component, so it is part of every checkpoint.

![Two selected teams: one is ready, the other is still setting up](evidence/machine-gun-team/arcs.jpg)

### Anti-Tank Team

Two soldiers with 60 health steer a missile into a vehicle up to 300 m away. They can do nothing against infantry. The team needs [Mechanized Systems](CentralDivideScenario.md) and comes from the Barracks.

| | Value |
| --- | --- |
| Range | 40 to 300 m |
| Damage | 290 before armor |
| Reload | 9 seconds |
| Missiles | 4, each costs 10 ammunition |
| Flight | 120 m/s |
| Setting up | 2 seconds, then 60° to either side, as with the [machine gun team](#machine-gun-team) |

A tank survives two hits from the front. Two hits from the side or the rear destroy it. The normal armor rule decides that.

The team steers the missile until it hits, so it has to stand still and see its target. A missile that is lost never comes back: it turns away and falls to the ground. The status of the selected team names the reason for 5 seconds.

| Reason | What happened |
| --- | --- |
| `SMOKE IN BETWEEN` | Smoke hides the target. The missile misses in every case |
| `TARGET OUT OF SIGHT` | A house, a wall or a hill came in between |
| `CREW PINNED DOWN` | Fire pinned the team |
| `CREW MOVED` | The team got another order |
| `TARGET ALREADY DESTROYED` | Somebody else was faster |

**Smoke against missiles:** tanks and scouts launch their smoke by themselves one second after a missile is fired at them, if they have a charge. A missile from less than about 120 m arrives before the smoke. Nobody notices a launch that their own side does not see, so a hidden shooter with a scout as its eyes reaches them without smoke. `SMOKE ON ORDER ONLY` in the combat ring (`K`, sixth page) keeps the charges for the player, `SMOKE WHEN AIMED AT` is the default. The setting belongs to each vehicle and is saved. The vehicles of all sides follow the same rule.

In 50 battles with fixed seeds the team stands 110 to 260 m away from a single tank that uses its smoke. After 90 seconds it has destroyed the tank 31 times from the side and 3 times from the front. A tank that drives at the team from the front always gets through, because its smoke stops the first missiles. A rifle squad that attacks the team wins all 50 fights without a loss. `GuidedMissileTests` plays all of them.

The computer opponents build one team for every two armored vehicles that they have identified, at most three.

### Jamming Vehicle

A light vehicle without a weapon that breaks the radio links of drones. It needs no ammunition, but it gives itself away. The Vehicle Factory builds it after the research `Unmanned Systems` (60 Steel, 70 Electronics, 60 Fuel, 8 Ammunition for its one smoke charge).

![A jamming vehicle between two trucks. A drone of each side has lost its link](evidence/jamming-vehicle/active.jpg)

![The vehicle from close by. The purple arcs show that it works](evidence/jamming-vehicle/close.jpg)

| | Value |
| --- | --- |
| Reach | 220 m around the vehicle |
| Start | 2 seconds after it stands and is switched on |
| Health | 140, armor of a light vehicle |
| Fuel | 0.15 each second while it works. Without fuel it stops |
| Located from | 600 m, within a square of 40 m |

- **Switch it** with `JAM RADIO LINKS` and `STOP JAMMING` in the combat ring. While it drives it does not work. After the next halt it starts again by itself.
- **All drones** inside the circle lose their link, the own ones as well. Recon drones drift and land, attack drones miss their target. A team inside the circle starts no drone.
- **Guided missiles** that fly through the circle lose their way in 45 of 100 cases.
- **More than one** jammer in the same place changes nothing.
- **The other side** sees a broken link above its own drones and teams. From 600 m it also gets a contact without an identity, `RADIO SIGNAL / POSITION ROUGH`. A right-click with artillery on this contact fires at the area, which is small enough for the shells to hit.
- **The own side** sees the circle around a selected jammer. It has gaps while the jammer does not work.

In `JammingTests`, ten attack drones attack a column of five vehicles. They destroy vehicles worth 313 resources without a jammer and nothing with one. The team can still drive around the circle, wait until the column moves on, or call the artillery.

The computer opponents do not build the vehicle yet.

![A missile on its way to a tank](evidence/anti-tank-team/missile.jpg)

### Mortar Team

Three soldiers with 70 health fire bombs over houses, walls and hills. The team keeps infantry down that no direct fire can reach. It needs Field Engineering and comes from the Barracks.

| | Value |
| --- | --- |
| Range | 60 to 350 m |
| Damage | 45 within 9 m, less towards the edge |
| Reload | 5 seconds |
| Rounds | 24, each costs 2 ammunition |
| Scatter | 6 m while the own side sees the target, otherwise 12 m |
| Setting up | 3 seconds, then 45° to either side |
| Suppression | Every burst within 24 m |

Order it like [artillery](ArtilleryAndIndirectFire.md): select the team, choose the fire mission and click the ground. The circle at the pointer shows where the bombs can land. Its color and size change with the sight on that place. The order stops the team, turns the weapon and sets it up. Any order to move ends it. The smoke fire mission works as well.

![A mortar crew on a street right after a shot: the gunner and the loader kneel at the tube, a third soldier secures](evidence/mortar-team/firing-crew.jpg)

**Against a trench:** the bombs pin a squad in a trench within three rounds, but 85% of their damage stays outside. In 50 shellings with all 24 rounds and fixed seeds the mortar never destroyed the squad, which kept 36% of its health on average. In the open nobody survived. To take the trench, send a rifle squad while the bombs fall. `MortarTeamTests` plays all of them.

The team cannot defend itself, cannot fire at a place that its side has never seen, and cannot enter a house. The computer opponents build one or two against identified infantry, weapon positions and bunkers.

### Recon Team

Two soldiers with 50 health find the enemy without being seen and point out targets for the guns. The Barracks train them without research for 28 Steel, 38 Electronics, 5 Fuel and 27 Ammunition. That includes their [drone](#recon-drone).

![A recon team in its observation post, with its far sector and a marked enemy](evidence/recon-team/post.jpg)

| | Value |
| --- | --- |
| Sight | 220 m all around |
| Observation post | 360 m within a sector of 120°, after 4 seconds without movement |
| Hidden | Enemies detect the team only from half their range, 3 seconds after it last moved or fired. A rifle squad sees it from 75 m instead of 150 m |
| Mark | Own mortars and artillery scatter half as much within 40 m of the marked enemy |
| Weapon | Two carbines, 100 m. The team starts with `RETURN FIRE`, so that it does not give itself away |

- **Observe:** move the team to its place and drag the order to choose the direction. While it is selected, the sector and the time that is left show on the ground. The team loses the far view as soon as it moves or turns.
- **Mark:** the team always marks one enemy that it sees itself. What own guns fire at comes first, then what is worth most. Two teams mark two enemies. An orange cross-hair shows the mark on the ground and on the minimap.
- The mark ends in the tick in which the team loses sight of the enemy, even when others still see it. The enemy never learns about it.
- Woods that block the view still hide everybody beyond 32 m. Nets and standing still do not add up.

The computer opponents send one team ahead of their line ([special units of the opponent](SkirmishOpponent.md#special-units)).

### Marksman Team

Two soldiers with 45 health stop weapon crews and slow down the soldiers that a side needs most. The Barracks train them after Field Engineering for 50 Steel, 37 Electronics, 5 Fuel and 18 Ammunition, which is 1.8 times the raw materials of a rifle squad.

![A marksman team aims over open ground at a machine gun team](evidence/marksman-team/aiming.jpg)

| | Value |
| --- | --- |
| Weapon | One shot every 4 seconds, 320 m. 30 damage against infantry, none against vehicles, armor and buildings |
| Hit | Takes at least one soldier out in the open and suppresses the squad for some seconds |
| Setup | 2 seconds, then it covers a sector of 90° |
| Sight | 165 m all around, 330 m within the sector |
| Hidden | Enemies detect the team only from 60% of their range, 3 seconds after it last moved or fired |
| Ammunition | 24 shots |

- **Whom it takes first:** weapon crews such as machine gun, missile and mortar teams come first, then engineers, medics and scouts, then everybody else. The combat menu changes it to `SPECIALISTS FIRST` or `NEAREST TARGET FIRST`. If somebody more valuable comes into sight, the team changes its target at once. An attack order always counts more.
- **The shot gives it away:** for 3 seconds every enemy who has the place in sight sees the team. Enemies on the ground within 220 m who do not see it hear the shot. They get a contact without a type, whose place is rounded to 32 m, and a circle shows it for some seconds. Farther away nobody notices anything.
- The usual rules for a clear shot apply. Hills and houses stop it. Woods and smoke hide the target.
- **Weakness:** a rifle squad that comes within 80 m wins, even against a team in cover. Keep somebody close to it, and move it after some shots.

In 50 battles with fixed seeds, one team in cover stopped a machine gun team that came over 300 m of open ground, and lost against a rifle squad that began 80 m away. `MarksmanTeamTests` plays them.

The order of the targets is data of the weapon (`WeaponDefinition.PreferredTargets`), and so is the distance at which a shot is heard (`HeardMeters`). Other units can use both. The computer opponents build one against four or more identified squads ([special units of the opponent](SkirmishOpponent.md#special-units)).

### Air-Defence Team

Two soldiers with 50 health bring down what flies low. The Barracks train them after Field Engineering for 40 Steel, 24 Electronics, 5 Fuel and 40 Ammunition.

![An air-defence team has fired a missile at a drone](evidence/air-defence-team/launch.jpg)

| | Value |
| --- | --- |
| Weapon | Seeking missiles, 30 to 450 m, up to 160 m above the ground. 110 damage |
| Locks on | 2 seconds before every missile |
| Next missile | after 8 more seconds |
| Ammunition | 4 missiles |
| Sight | 200 m. Other units have to find what is farther away |

- **It has to stand still** and see the target while it locks on. A circle around the target closes until the missile leaves, and selected teams show a broken line to it. The enemy does not see this.
- **After the launch the missile finds its way by itself.** The team can leave at once. Hills and houses stop the missile, and so does a target that turns away sharply close by.
- `HOLD FOR AIR` waits until the target is in the inner two thirds of the range.
- It fires from trenches, from houses and out of open vehicles such as the Troop Truck, as long as these stand still.
- **Weakness:** it has nothing against the ground. A single rifle squad ends it. Many drones at once are cheaper than its missiles, so leave these to the [Flak Tank](#flak-tank).

![The circle closes around the drone while the team locks on](evidence/air-defence-team/locking.jpg)

`AirDefenceTeamTests` checks these rules. The computer opponents do not build the team yet.

### Assault Squad

Four soldiers in heavy armour take what riflemen only hold: houses, trenches and fortified lines. The Barracks train them after Mechanized Systems for 42 Steel, 9 Electronics, 5 Fuel and 48 Ammunition, which is 1.6 times the raw materials of a rifle squad.

![Two assault squads throw grenades over a wall at the riflemen behind it](evidence/assault-squad/grenades.jpg)

| | Value |
| --- | --- |
| Health | 130 |
| Speed | 7.5 m/s, a little faster than riflemen |
| Weapon | Submachine guns, 90 m |
| Hand grenades | 10 to 30 m, 40 damage within 5 m, one every 10 seconds, 4 ammunition |
| Charge | 5 seconds of work, 900 damage to a solid obstacle, 10 ammunition |

- **Inside a house** the squad counts 1.75 times as strong as riflemen with the same health, and its grenades cost the defenders 30 health instead of 10. At equal cost it wins at least two of three assaults on ready riflemen. Riflemen win less than half of theirs. [Storming a building](#storming-a-building) explains the fight, and the badge with the odds knows the squad.
- **Grenades** fly on their own at identified enemy infantry in cover, for example in a trench or behind a wall. Cover does not protect against them. Nobody throws where an own squad stands or could run to in time, nor with a [fire policy](#fire-policy) other than fire at will.
- **Charges:** right-click an enemy wall, tank trap, weapon position, bunker, wire or minefield. The squad walks there, sets the charge and opens the obstacle at once. One order is one charge, and one charge opens even an intact bunker. Every other order ends the work. An engineer takes longer for wire and mines, needs no ammunition and goes on with the next segment.
- **Weakness:** open ground. Riflemen of the same cost who see it coming from 150 m win. Use smoke, vehicles or the cover of houses to get close.

`UnitDefinition.Assault` (`AssaultKit`) holds the grenade, the skill inside and the charge, so other units can get them too. `ArtilleryWeaponDefinition.ReachesBehindCover` is what makes a grenade ignore cover. `AssaultSquadTests` plays the fights. The computer opponents build two against identified infantry and strongpoints ([special units of the opponent](SkirmishOpponent.md#special-units)).

### Patrol Vehicle

An open car with a machine gun on its roof brings one squad anywhere fast. The Vehicle Factory builds it without research for 50 Steel, 16 Electronics, 42 Fuel and 28 Ammunition, which is 70% of the price of a scout vehicle.

![Two patrol vehicles pass an engineer team, one with a squad on board](evidence/patrol-vehicle/driving.jpg)

| | Value |
| --- | --- |
| Speed | 21 m/s, faster than every other ground unit |
| Health | 110, with the armor of the scout vehicle |
| Weapon | Machine gun, 180 m, against infantry and light vehicles |
| Room | One squad |
| Sight | 220 m, no radar |

- **The squad fires on the move:** it uses its own weapons and its own ammunition, but only half as fast as on the ground. It follows the fire policy of the vehicle and picks its own targets. As in every vehicle, nobody can hit it as long as the vehicle lives.
- **Crews ride along only:** machine gun, missile, mortar and marksman teams have to set up on the ground before they fire.
- Getting in and out works as with the [infantry fighting vehicle](#infantry-fighting-vehicle), also under fire. It has no smoke.
- **Escort:** the [protect order](#protect) and the convoy escort work as for any other armed vehicle.
- **Weakness:** one hit of a tank gun destroys it, and rifles do so within some seconds. It survives the splinters of a mortar shell that kill a small team. The squad inside loses 60% of its full health with the vehicle.

`UnitDefinition.PassengerFire` holds how fast passengers fire. 0, the value of all closed vehicles, means not at all. The computer opponents use it for raids on supply ([special units of the opponent](SkirmishOpponent.md#special-units)).

### Troop Truck

A truck without weapon and armor takes four squads far across the map. The Vehicle Factory builds it without research for 50 Steel, 10 Electronics and 110 Fuel, about the price of a cargo truck.

![Troop trucks beside a road with squads at the tailgate](evidence/troop-truck/loading.jpg)

| | Value |
| --- | --- |
| Speed | 20 m/s on roads and streets, 13 m/s beside them |
| Health | 140, with the thin armor of the logistics trucks |
| Room | Four squads, which cannot fire from inside |
| Sight | 170 m, no radar |

**`BRING TO`** in the command ring asks for a place on the ground or on the minimap and does the rest:

1. Every selected squad walks to the nearest free truck within 120 m. If vehicles are selected too, the squads take those, and those can also be other vehicles with room. Whoever finds no place walks to the goal.
2. A truck sets out as soon as its squads are on board. It takes the road wherever that saves time, and never one over a broken bridge.
3. At the goal the squads get out and take their places. The trucks stop behind them.
4. The empty trucks drive back to where they waited. On the way back other groups can have them already.

- **Enemies:** the truck stops 60 m outside the range of the next enemy ahead that your side knows of, or 260 m before a contact that nobody has identified. The squads get out and walk the rest. Hidden enemies are a risk, so send scouts first.
- **A lost truck:** its squads get out as with every [vehicle](#infantry-fighting-vehicle) and walk on to the same goal.
- **Rally points:** new squads take a free truck next to their barracks when the rally point is more than 600 m away. The truck waits 20 s for more squads with the same goal.
- Every other order ends the trip. `BOARD` and `UNLOAD HERE` work as well.

Forty squads with twenty trucks need 187 s for a way of 2.7 km over the northern bridge of Central Divide. On foot it takes 489 s, and their supplies do not last that long.

`RoadMap` finds the fastest way over the roads of the map and the streets of its settlements. `TroopShuttleSystem` runs in the order phase and holds each trip in `ShuttleOrder` and `RideOrder`. `TroopTruckTests` drives the trips. The computer opponents build one once they have six squads, and let the squads get out 320 m in front of the goal ([special units of the opponent](SkirmishOpponent.md#special-units)).

### Armoured Carrier

An eight-wheeled vehicle that brings three squads through machine-gun fire over the last kilometre. The Vehicle Factory builds it after Industrial Standardization for 96 Steel, 18 Electronics, 55 Fuel and 40 Ammunition, which is 55% of the price of an infantry fighting vehicle.

![An armoured carrier with open doors, and squads that gather behind its hull](evidence/armoured-carrier/doors.jpg)

| | Value |
| --- | --- |
| Speed | 15 m/s on roads, 12.8 m/s beside them |
| Health | 260 |
| Armor | Rifles and machine guns cannot hurt it. One anti-tank missile destroys it |
| Weapon | Heavy machine gun, 200 m, against infantry and light vehicles |
| Room | Three squads, which cannot fire from inside |
| Smoke | One charge |

- **Doors on both sides and at the rear:** all three squads are out two seconds after the doors begin to open. They gather behind the side of the hull that looks away from the enemy. If the enemy is behind the vehicle, that is its front.
- **Cover:** as long as it stands, its hull protects squads beside it like a wall, 45% less damage from the other side. That counts for every squad, also for hostile ones. Squads under fire run there by themselves. A moving hull protects nobody.
- **After the squads are out**, it does what `ADVANCE` in the command ring says. The setting is the same as for infantry:

| Setting | What the vehicle does |
| --- | --- |
| Balanced | Stays where it is, as cover |
| Careful | Drives 110 m away from the enemy. Without a known enemy within 300 m it stays |
| Fast | Follows its squads 22 m behind them, as with the [protect order](#protect), and supports them |

- It never pushes its own squads. Before it leaves, it looks for a way past them, and when it follows, it waits until they are 12 m away. Every other order ends its behaviour.

Getting in, getting out under smoke and the loss of the vehicle follow the rules of the infantry fighting vehicle below.

Six squads with two carriers took a village with three machine-gun teams in all of 30 battles and lost 0.03 squads on average. On foot the same squads took it 7 times and lost 4.9 of 6.

`UnitDefinition.SideDoors` switches on the doors, the cover and the behaviour, so other vehicles can get them too. `CarrierConduct` finds the sheltered side and the way back. `DerivedCoverSystem` keeps the cover. `ArmouredCarrierTests` plays the battles. The computer opponents choose between it and the Infantry Fighting Vehicle ([special units of the opponent](SkirmishOpponent.md#special-units)).

### Missile Carrier

A light vehicle with four ready missiles that destroys tanks from far away and does not survive a direct fight. The Vehicle Factory builds it after Mechanized Systems for 62 Steel, 44 Electronics, 30 Fuel and 80 Ammunition, about half the price of a battle tank.

![A missile carrier loads the next missile](evidence/missile-carrier/loading.jpg)

| | Value |
| --- | --- |
| Speed | 15 m/s on roads |
| Health | 190, with the armor of a scout vehicle |
| Range | 60 to 380 m. It sees 310 m far, so somebody else has to find targets beyond that |
| Damage | 290 per missile, like the anti-tank team. No use against infantry |
| Missiles | 4 on the launcher and 4 in reserve, each costs 10 ammunition |
| Loading | 12 seconds for each missile, one after the other |

- **It fires from a halt.** Three quarters of a second after it has stopped the launcher is ready. The launcher turns to every side and the vehicle does not have to.
- **It loads while it stands** and has no target, or as soon as the launcher is empty. The badge above the selected vehicle shows `MISSILES 1/4, LOADING 40%`, and the missile comes forward on its rail. Missiles that are fired are missing on the vehicle.
- **It changes its position by itself** after it has fired. It looks for the nearest place 60 to 150 m away that no known enemy can see, and never drives towards the target. If there is none, it simply drives farther away. `ADVANCE` in the command ring says when it leaves:

| Setting | When the vehicle leaves |
| --- | --- |
| Careful | After every missile |
| Balanced | When the launcher is empty, after a hit, or 3 seconds after the target is gone |
| Fast | Never |

- `HOLD POSITION`, a [protect order](#protect), planned orders and a way to supplies also keep it in its place. Every order of the player comes first.
- Smoke, houses and hills between vehicle and target stop its missile, with the same messages as for the [anti-tank team](#anti-tank-team).

Two carriers cost as much as one battle tank. From an ambush 330 m beside its way they destroyed it in all of 12 battles without a loss, with a recon team as their eyes. In the open at 150 m the tank won all of 12 battles.

`UnitDefinition.ChangesPosition` switches on the behaviour and `WeaponDefinition.RoundReloadTicks` the loading one by one. `MissileCarrierSystem` runs in the order phase and keeps both in `MissileRack`. `MissileCarrierTests` plays the battles. The computer opponents build one or two against identified armored vehicles and keep them behind their line ([special units of the opponent](SkirmishOpponent.md#special-units)).

### Light Tank

A fast tank that turns flanks, uses gaps and hunts supply. The Vehicle Factory builds it after Industrial Standardization for 124 Steel, 36 Electronics, 64 Fuel and 19 Ammunition, 60% of the price of a battle tank.

![Two light tanks fire at trucks while they drive](evidence/light-tank/hunt.jpg)

| | Value |
| --- | --- |
| Speed | 15 m/s, a battle tank drives 10.5 m/s |
| Health | 320 |
| Armor | 80 front, 45 side, 32 rear |
| Gun | 75 mm, 56 damage every 0.8 seconds, penetration 105, range 230 m. No use against infantry |
| Smoke | Two charges |

- **It fires while it drives** and keeps 85% of its rate of fire. `ATTACK MOVE` does not stop it, so it drives through to the destination and fires on the way.
- **From the front it needs about 17 hits for a battle tank,** from the side ten. Three battle tanks lost no vehicle to five light tanks for the same price from the front in all of 20 battles. From the side the light tanks won all of 20 battles.

**Hunt:** `HUNT` in the combat ring (`K`) and a click on the ground or the minimap send light tanks to an area.

- They follow identified enemies whose front their gun pierces: trucks, scouts, carriers, artillery and infantry fighting vehicles. They keep about 110 m away and fire on the move.
- As soon as an identified enemy with a stronger gun can reach them, such as a battle tank or an anti-tank team, they break off and drive out of its reach or behind cover. They do not return into its reach for 25 seconds.
- They never go farther than 250 m from the middle of the area. If the only way to a target leads out of it, they let it go. Only a supply trip leads them farther away, and they return afterwards.
- Without a target they wait in the middle of the area. The hunt ends with the next order.

`UnitDefinition.DrivingFire` switches on both. `HuntSystem` runs in the order phase and keeps its state in `HuntOrder`, which is part of a move command as `MoveShape.Hunt`. `LightTankTests` plays the battles. The computer opponents use it for raids when they know enemy vehicles ([special units of the opponent](SkirmishOpponent.md#special-units)).

### Assault Tank

The answer to bunkers, walls and minefields at the end of a long build-up. The Vehicle Factory builds it after the research Heavy Armour for 546 Steel, 169 Electronics, 281 Fuel and 52 Ammunition, 2.6 times the price of a battle tank.

![An assault tank rolls through mines and wire](evidence/assault-tank/lane.jpg)

| | Value |
| --- | --- |
| Speed | 7 m/s, and it turns slowly |
| Health | 1,100 |
| Armor | 380 front, 140 side, 90 rear |
| Main gun | 420 damage every 9 seconds, penetration 210, range 260 m. The shell also hurts everybody within 9 m of the target |
| Second gun | Machine gun on the turret, range 160 m, only against infantry |
| Fuel | 0.1125 per metre, a battle tank needs 0.045 |
| Repair | Takes twice as long and twice as much material for every point of health |

- **The front takes about 20 shells of a battle tank,** the rear and the sides ten. Three anti-tank teams that fire from both sides, or two missile carriers with a recon team 200 m away, destroy it for a lower price. They won all of 12 battles each.
- **The second gun aims on its own.** It fires at the nearest infantry while the main gun fires at something else, and keeps to the fire policy of the tank.
- **It opens a lane.** Its rollers set off mines without harm, and its tracks flatten wire. Whoever follows in its track finds the segment empty. A right click on known mines, wire, a wall or tank traps sends it there to clear that one obstacle: 3 seconds for mines and wire, 8 seconds for a wall. Bunkers and weapon positions need its gun.
- **It is too heavy for some bridges.** A map can mark a crossing as weak with `IsWeak`. The way of the tank then leads around, and all other vehicles still use the bridge. The tooltip of a bridge says whether it carries all vehicles, and the preview of a move order crosses out the bridges that are too weak. On the existing maps every bridge carries it.

`NavigationMovementClass.Heavy` is the weight class of the tank. `SecondGunSystem` fires the machine gun, `MineRoller` marks vehicles with rollers and `HeavyRepair` holds the factor of the repair. `AssaultTankTests` covers all of this. The computer opponents research and build one against two or more identified strongpoints ([special units of the opponent](SkirmishOpponent.md#special-units)).

### Recon Drone

Every recon team carries a drone for a look over the next hill. It is quiet, sees everything within 200 m from above and marks targets like its team.

![A drone hovers over an enemy battery and marks it, a second one flies back](evidence/recon-drone/watch.jpg)

![The drone from close by](evidence/recon-drone/close.jpg)

| | Value |
| --- | --- |
| Link | 700 m around the team |
| Flight | 90 seconds, then 15 seconds for a new battery |
| Speed and height | 18 m/s, 60 m low or 110 m high |
| Seen by | eyes within 120 m, radar as usual, nobody hears it |
| Health | 8 |
| Replacement | 6 Steel and 14 Electronics, 20 seconds next to a place that sends new soldiers |

- **`DRONE`** in the combat ring (`K`, ninth page) starts it. A click on the ground lets it watch that place, a click on a unit lets it follow the unit. An enemy that nobody sees any more ends that, and the drone watches the last known place.
- **`DRONE CIRCLE`** flies around a place with a radius of 90 m, **`DRONE BACK`** brings it home. The team or the drone can be selected for all orders. The drone also takes normal move orders.
- While one of the two is selected, a large circle shows the link, a small one under the drone the remaining time, and the lines below it the ground that it sees. All turn amber near the end.
- The drone never leaves its link by itself. It flies back in time, also from a task. When the team moves away, it follows.
- If the team is destroyed or gets too far away, for example in a vehicle, the drone lands where it is and is lost.
- `FLY LOW` and `FLY HIGH` on the tenth page change the height. High up it is safer from rifles but sees a smaller part of the ground.

**Shooting it down:** rifles need about three seconds on average, machine guns as well, a flak tank one burst of 1.4 seconds. The numbers come from 24 fights each with fixed seeds in `ReconDroneTests`.

The drone is a tool of the team. It does not appear in the production menu, does not count for the army in the statistics and earns no experience. The computer opponents do not use it.

### Drone Team and Attack Drones

Three soldiers carry four small drones with a charge. Each drone flies into a vehicle and is gone afterwards. The team comes from the barracks after the research `Unmanned Systems` at the Radar Installation (50 Steel, 80 Electronics).

![An attack drone dives onto a tank. A red triangle warns of an enemy drone that comes for an own truck](evidence/drone-team/strike.jpg)

| | Value |
| --- | --- |
| Team | 34 Steel, 58 Electronics, 5 Fuel and 48 Ammunition, 65 health |
| Range | 60 to 900 m. Somebody of the own side has to see the target, the team itself does not |
| Launch | one drone every 10 seconds, at most two in the air, 12 ammunition each |
| Speed and height | 26 m/s, 40 m above the ground, dives at 34 m/s |
| Hit | 290 damage from above, less where the armor is thicker. A battle tank dies after two hits, from behind after three |
| Targets | vehicles only |
| Health of a drone | 5 |
| Limit | 24 attack drones of one side in the air |

- **Attack** as with any other weapon: right-click a vehicle, or let the team choose. A dashed amber line shows each own drone and its target. The status of the team counts the drones that are left.
- **Approach:** a drone normally comes down steeply onto the roof. From behind it flies flat into the engine.
- **Lost sight:** when nobody sees the target for 3 seconds before the dive, the drone turns back and can be used again. If the target disappears during the dive, behind smoke for example, the drone hits the ground.
- **Woods** stop every second drone. Houses in the way stop all of them.
- Without its team a drone goes down where it is.
- **New drones** come where new soldiers come from: next to a Barracks, a Field Depot or an infantry fighting vehicle. The ammunition comes with the supply trucks.

**What helps against them:** a red triangle appears around an own vehicle as soon as its crew notices a drone, which is at 130 m. A vehicle with a smoke launcher then covers itself, if it has a charge left. Everything that reaches the air shoots at the drones. In `StrikeDroneTests`, ten drones attack a column of five vehicles that have used their smoke. They destroy vehicles worth 313 resources and cost 280. When a flak tank replaces one of the vehicles, they destroy nothing.

The computer opponents build it for [attacks from the air](SkirmishOpponent.md#attacks-from-the-air).

### Infantry Fighting Vehicle

The Vehicle Factory builds the `Infantry Fighting Vehicle` after Mechanized Systems. It carries two squads of any infantry
to the front at 13.5 m/s, which is about twice as fast as they walk, and supports them with an autocannon.

![An infantry fighting vehicle on a village street with its ramp down while a squad gets out](evidence/infantry-fighting-vehicle/ramp-down.jpg)

**Getting in:** select squads and right-click a vehicle with free places, or select squads and vehicles together and choose
`BOARD` in the command ring. Every squad takes the nearest vehicle that has a place left. Without a selected vehicle, own ones
within 120 m count. The vehicle stops, waits and lowers its ramp when the first squad is 14 m away.

**Getting out:** `UNLOAD HERE` and `UNLOAD UNDER SMOKE` ask for a place on the ground or on the minimap. The vehicle drives
there, lowers its ramp and lets the squads out one after the other. If other vehicles block the last 25 m, it stops there.
If there is no way at all, the squads get out after ten seconds and walk the rest. With smoke it first launches one of its two
charges. All three orders can be queued.

**Inside:** the squads keep their health and supplies, burn no fuel, and can neither be hit nor see, fire or be selected. Only from the open [patrol vehicle](#patrol-vehicle) they fire. The
vehicle shows `SQUADS 1/2`, and its places when the pointer rests on it.

**When the vehicle is destroyed**, every squad lies pinned next to the wreck and loses 60% of its full health. Whoever had less
than that dies. The place is searched in rings around the ramp and has to be open ground in a straight line from the vehicle,
so nobody ends up behind a wall, in a house or in a river next to a bridge. If there is no such place, the squad gets the
place of the vehicle itself.

| Rule | Value |
| --- | ---: |
| Squads per vehicle | 2 |
| Ramp opens or closes | 1 s |
| Time between two squads | 0.8 s |
| Health lost with the vehicle | 60% of the full health |
| Autocannon | 18 damage, 72 penetration, 200 m, 4 shots per second, suppresses within 9 m |

**Computer opponent:** it builds two vehicles once its first attack force stands. Squads that set out for a goal more than 500 m
away ride there and get out 180 m before it, or at once when the vehicle has lost 40% of its health. Until all of them are out,
neither the squads nor the vehicle get other orders.

`TroopTransportSystem` runs in the order phase before movement. A passenger keeps its entity and only loses the components with
which it moves, sees, fires and can be hit. It gets them back from its definition. Infantry walks around the oriented hull of
such a vehicle instead of around a circle, because the way to the ramp leads close along it.

### Smoke

Smoke blocks sight for a short time. It does not stop shots, movement or radar. `SmokeSystem` owns the clouds in the simulation, and the [sight checks](CoverAndVisualOcclusion.md#smoke) and the picture both read the same circles.

| Source | Clouds | Radius | Place | Duration |
| --- | ---: | ---: | --- | ---: |
| Launcher of tanks and scouts, one charge | 3 | 10 m | wall 26 m in front of the vehicle | 20 s |
| Artillery smoke round | 1 per round | 16 m | impact | 30 s |

![A tank launched a wall of three smoke clouds](evidence/smoke/smoke-wall.jpg)

A cloud grows for 2 seconds and shrinks for the last 3. All sides see and are blocked by the same smoke.

The combat ring has three orders for it (`K`, fourth and fifth page):

- `LAUNCH SMOKE` puts the wall toward the nearest known enemy within 300 m, otherwise straight ahead. The current order of the vehicle continues.
- `RETREAT WITH SMOKE` launches in the same way and retreats to the chosen place. Selected units without a charge just retreat.
- `SMOKE FIRE MISSION` is an artillery mission whose rounds make smoke instead of damage. It costs the normal ammunition.

A vehicle carries 2 charges. Vehicles closer than 10 m to a wall of the same tick share it and keep their charge. A [supply provider](BattlefieldSupply.md#smoke-charges) refills them. At most 64 clouds exist at once; a new one then replaces the cloud that would end first.

The computer opponents cover squads that are pinned down on open ground, with mortars or with the launchers of vehicles next to them. Their vehicles also launch smoke by themselves [against missiles](#anti-tank-team).

### Treatment and New Soldiers

An experienced squad is worth keeping, so there are two ways back to full strength. Treatment is free but ends at 60% of the
full health. Everything above that are new soldiers, who are paid from the stock of the place that sends them.

![A medic kneels beside a wounded soldier at the edge of a village street](evidence/field-medicine/medic-at-work.jpg)

| Place | Range | Treats | Sends new soldiers |
| --- | ---: | --- | --- |
| [Aid Station](BuildingPlacementAndConstruction.md#field-defences) | 35 m | yes | yes, from its own stock |
| Barracks | 35 m | no | yes, from its own stock |
| Infantry Fighting Vehicle | 15 m | no | yes, from 24 Steel and 6 Electronics on board, which a supply provider refills |
| Field Medic | at the squad | only soldiers who still stand | no |

**Order:** `REINFORCE` in the combat ring (`K`) sends every damaged squad of the selection to the nearest place that has
material, and on to the next one if that runs out. The squad stays there until it is complete and leaves with the next order. Squads that are in range anyway are
treated without an order, but get no new soldiers before they are ordered to, or retreat there.

**Price:** the lost share of the price of the squad in Steel and Electronics, and three times the build time of that share. A rifle
squad with one soldier left pays 18 Steel and 4.5 Electronics instead of 24 and 6. Nothing is restored
before the material has left the stock. Without material the squad still gets the free treatment and shows what is missing.

**Under fire** neither treatment nor reinforcement goes on. A squad counts as calm when it is not suppressed and has no target.

**Retreat to recovery** leads infantry to the nearest of these buildings and vehicles to the nearest place with Steel. A mixed
group goes where most of its damaged units find help. The Steel repair at Command Cores and Supply Depots now only works for
vehicles.

**Field Medic:** the Barracks train one unarmed soldier after Field Engineering. Without orders the medic stays within 16 m
of the nearest squad and looks for wounded soldiers in squads within 40 m that are not in a fight. The medic pulls one of them behind the nearest cover,
walking backwards, and treats the soldier for four seconds. After that nobody who still stands in the squad is wounded, but no one who
fell comes back. Every order of the player goes first, and `HOLD` keeps the medic within 20 m. Other units pick a medic last
as a target.

| Rule | Value |
| --- | ---: |
| Free treatment | up to 60% of the full health, 2% per second |
| New soldiers | up to 100%, three times the build time |
| Treatment by a medic | 4 s, up to the full health of the soldiers who still stand |

**Computer opponent:** squads below 60% health go for new soldiers if a place with material is within 350 m, and return to the
fight if it runs out. It trains one Field Medic.

**On the map** each squad that recovers shows a line above it, such as `NEW SOLDIERS 3/4`. The figures of the squad follow its health,
so the new ones walk up from behind.

`FieldMedicineSystem` runs in the Supply phase right after the repair of vehicles. The wounded soldier whom a medic treats is only a
figure of the picture. In the simulation the squad stays one unit and only its health changes.

### Clearing Obstacles

Combat Engineers remove [barbed wire and mines](BuildingPlacementAndConstruction.md#wire-tank-traps-and-mines) of an enemy with a right click. An [assault squad](#assault-squad) blows up one of them, or a wall, tank trap, weapon position or bunker.

### Recovering Wrecks

A lost vehicle or aircraft leaves steel on the field. Combat Engineers of either side take a wreck apart with a right click. The pointer shows how much steel the wreck gives.

| Rule | Value |
| --- | --- |
| Steel | 20% of the steel in the price of the lost unit, 42 for a battle tank |
| Time | 15 seconds of work at the wreck, no matter how many squads stand there |
| Next wreck | the nearest visible one within 60 m, up to 140 m from the first |

- **Automatic mode:** after the first wreck the squad goes on by itself. Several squads share the wrecks. Every other order ends the work.
- **Under fire** the squad stops and defends itself. What is done stays done, and the work goes on as soon as it is calm. Another squad can finish it too.
- **Afterwards** the wreck and its cover are gone. The steel lies there as a pile. Piles within 40 m of each other become one.
- **Transport:** Cargo Trucks fetch the steel as soon as a store or a plant wants steel, like goods from any other place. Nobody gets it without transport. An enemy can [take or destroy the pile](AirSupply.md), and engineers can build field defences from it.
- Soldiers, small drones and buildings leave no steel. An aircraft can be recovered once its wreck has come down.

Players now see every wreck on ground that they see, also those of the enemy.

### Experience and Ranks

Units that survive become more valuable. Every unit has a `UnitExperience` component. `UnitExperienceRules` is the only place that hands out points and adds up bonuses.

| Points for | Amount |
| --- | --- |
| Damage to an enemy unit | 100 for as much damage as the unit has health itself |
| Damage to an enemy building | a quarter of that |
| Damage from the enemy that the unit survives | half of that |
| Fuel or ammunition for another unit under fire | up to 40 for a complete filling |
| A squad treated by a medic within 10 seconds after a hit | 8 |
| An obstacle cleared by engineers under fire | 15 |

A unit counts as under fire for 10 seconds after a hit or after shots that suppressed it. Hits on the own side, bridges and damage without an attacker give nothing. The highest number of points is 600.

| Rank | From | Reload | Recovery from suppression | Sight |
| --- | ---: | ---: | ---: | ---: |
| Seasoned | 100 | 5 % faster | 10 % faster | 5 % farther |
| Veteran | 250 | 10 % faster | 20 % faster | 10 % farther |
| Elite | 450 | 15 % faster | 30 % faster | 15 % farther |

The bonus per rank is `UnitDefinition.RankBonus`, so a unit type can have its own values. Weapons that hold a single round reload between their shots, so the bonus also shortens the time between those shots. The same goes for artillery. Weapons with a magazine only get a shorter pause for the change.

New soldiers bring no experience. A squad that replaces half of its soldiers keeps half of its points and may lose a rank. Treatment and repairs cost none.

The simulation is deterministic, so without chance the better of two equal units always wins. A test lets an elite tank and a new one notice each other at a random time within six seconds. The elite tank wins about 60 % of 200 such duels. Between rifle squads the first volley decides more, because it pins the other squad before anybody reloads. There an elite squad wins 53 % when one side fires up to half a second earlier.

The status card and the tooltip show the rank, the results, the way to the next rank and the bonuses of an own unit. One to three golden stripes above selected units show the rank. The tooltip of an enemy shows its rank only while the unit is identified. The report after the match names the [three best units of each side](AfterActionStrategicDebrief.md#best-units).

![Selected units with golden stripes above them](evidence/unit-experience/rank-marks.jpg)

The rules cost two component lookups for each hit and one for each shot, each suppressed squad and each sensor update. There is no setting for them because they are part of the simulation.

### Repair of Vehicles

`RepairRecoverySystem` runs in the Supply phase after damage resolution. Owned damaged vehicles inside an owned `RepairProvider` radius consume physical Steel from that provider's authoritative inventory and restore bounded Health. Command Cores and completed Supply Depots are the first recovery providers. Repair never creates material implicitly: a provider can restore Health only from Steel that physically exists in its inventory, so recovery remains coupled to the existing production/logistics economy without adding automatic high-priority transport demand. Infantry recovers in [another way](#treatment-and-new-soldiers).

Destroyed units are never repaired, and missing repair material produces an explicit `NoMaterial` recovery state.

## Read Models and Diagnostics

`UnitCombatReadinessReadModel`, `CombatGroupReadinessReadModel`, and `CombatReadinessDebugSnapshot` provide presentation-safe copies.

`TacticalCombatSystem.Metrics` reports ordered, engaging, pursuing, holding, retreating, intelligence-waiting units, and group assignments.

`AutomaticResupplyDecisionSystem.Metrics` reports low-supply evaluation, active/issued resupply orders, and unavailable-provider decisions.

`CombatReadinessSystem.Metrics` reports ready/degraded/combat-ineffective counts and average unit/group readiness.

`ShotForecaster` tells what the next hit of a unit would do to an identified enemy. It uses `HitDamageRules`, as the damage resolution does, and changes nothing. The player reads it beside the pointer, see [Aiming](GraphicalBattlefieldHud.md#aiming).

F2 can display current order/status, target/destination, pursuit leash, movement permission, resupply state, and Health/Fuel/Ammunition/readiness values. Combat diagnostics additionally expose suppression state, while the tactical player read model exposes Suppressed/Pinned counts, active repair count, and recovery-aware Retreat provider/reason. Presentation never calculates or changes tactical state.

## Tactical Test Opponent

`TacticalTestOpponentSystem` is a deterministic development opponent, not a strategic AI.

It uses the same legal simulation information and systems as player units:

- current `Identified` contact: direct Attack through the safe current-identification resolver;
- current `Detected` contact: AttackMove toward `LastKnownPosition`, never a hidden entity transform;
- low real Fuel/Ammunition: normal automatic resupply;
- low Overall Readiness: normal Retreat movement;
- no contact: Hold Position.

It has no global sensing, resource, damage, movement, targeting, or supply advantage.

`FactionIntelligenceStore.TryResolveCurrentlyIdentifiedEntity` resolves an opaque contact key to an entity only while that contact is currently `Identified` for the requesting faction.

## Development Battle

The Windows development client seeds a small two-sided tactical battle.

Blue receives four supplied direct-fire units under one grouped AttackMove, one supplied artillery unit with an opening three-round coordinate Fire Mission, visual/radar sensing, automatic resupply policies, and a friendly physical provider.

Red receives four supplied direct-fire units, visual/radar sensing, `TacticalTestOpponent` behavior, and its own friendly provider.

The battle uses the same fixed-tick systems as headless tests. Rendering/input do not select targets or apply damage.

## Correctness Coverage

Automated tests cover:

- explicit Attack with current intelligence;
- continued pursuit when terrain blocks direct fire inside nominal weapon range;
- pursuit inside and rejection outside the leash;
- AttackMove engagement pause and resume after visibility loss;
- Hold Position without pursuit;
- Stop cancellation of movement/targeting;
- deterministic group target spreading;
- readiness from Health/Fuel/Ammunition/Mobility/weapon state;
- automatic resupply through a real provider and real `BattlefieldSupplySystem` transfer;
- Retreat movement intent;
- Detected-coordinate versus Identified-entity behavior for the test opponent;
- group Strength after entity destruction;
- Normal → Suppressed → Pinned transitions, movement/fire consequences, and fixed-tick recovery;
- Steel-backed repair and explicit no-material behavior;
- recovery-aware Retreat provider selection and player command routing;
- reconnaissance identification enabling an artillery strike beyond the artillery unit's own visual range.

## Performance Coverage

The simulation BenchmarkDotNet host includes 100- and 1,000-unit tactical acquisition/coordination workloads exercising preparation, spatial target acquisition, current intelligence validation, Fire Policy/weapon compatibility, group candidate construction, and deterministic target spreading. Combined-arms coverage also includes 100/1,000-check terrain line-of-fire workloads and 100/1,000-unit suppression updates. `InfantryCoverBenchmarks` measures one tick of the cover search for 100 and 1,000 squads.

| Squads: 1,000 | Mean per tick |
| --- | ---: |
| Nobody under fire | 0.05 ms |
| 32 squads find a spot | 0.24 ms |
| 32 squads search in vain | 0.16 ms |

Measured on a shared 4-core Linux container with other work running (15 iterations). A tick lasts 50 ms.

Benchmark timing remains measurement evidence rather than a hardware-sensitive CI gate.

## Deferred Work

The first tactical layer deliberately leaves strategic/campaign opponent planning, morale beyond the current suppression model, flanking, dedicated maintenance resources, mobile repair specialization, faction-specific doctrine, multiplayer, and final combat-command UI polish to later work.

## Human Player Tactical Controls

The human player uses the same authoritative tactical commands as the simulation systems: Attack, AttackMove, Stop, Hold Position, Retreat, Retreat to Recovery, Suppress Area, Protect, the cover settings, and how infantry advances. `K` opens the combat section of the shared action palette. `Tab` selects an action and `Enter` activates it. Attack, AttackMove, Retreat, Fire Mission, Suppress Area, and Protect enter an explicit target mode; Stop, Hold Position, Retreat to Recovery, and fire-mission cancellation submit immediately. The optional Formation binding starts unbound; another permitted key can cycle Compact, Line, Column and Wedge. F3-F9 are retired. The selected formation remains preserved for AttackMove and Retreat.

`PlayerActionRequestDispatcher` and `PlayerActionRequest` live in the cross-platform game layer and are shared by the Windows client, interaction tests, and the bounded headless player-acceptance flow. They submit resolved player actions through `PlayerCommandGateway`; simulation commands remain the only tactical state authority. The gateway reports accepted, partial, and rejected target counts plus a causal tactical failure such as missing current identification, incompatible target class, unavailable artillery target, or range failure.

Direct Attack requires a current identified hostile target. The command adapter revalidates liveness, faction, health, targetability, current identification, ownership of the selected units, and weapon effectiveness before creating the existing `AttackCommand`. A copied target row is therefore not authority to attack later after intelligence becomes stale.

Stop and Hold remain distinct existing commands. Stop clears tactical intent through the existing stop semantics; Hold creates a stationary combat order that can engage in range without pursuing. Retreat continues to use real movement and can still interact with the existing supply/resupply systems rather than teleporting or restoring resources. Retreat to Recovery resolves an owned support destination from current damage/supply needs and then submits the same existing Retreat/formation/navigation path.

## Active-state recovery qualification

GroupedResupplyAndReplacementRoundTripThroughSaveAndReplay uses the normal MatchRuntime systems with an explicit reproducible initial composition, finite Ammo stock and supported recorded PlayerTacticalActionCommand / PlayerLogisticsActionCommand adapters. It captures active grouped partial resupply, a replacing Hold order and subsequent normal navigation. Each checkpoint is serialized, restored and replayed, with complete authoritative hashes checked immediately and during continued ticks. The same-generation combat group and current command remain authoritative; no private command type or test-only persistence exception is accepted.

## Explicit engagement policies

The existing Combat ring now exposes Hold Fire, Return Fire and Fire At Will through owned tactical commands, independent of movement/queued orders. See [tactical groups and engagement rules](TacticalGroupsAndEngagement.md) for precedence, component coverage and persistence.
