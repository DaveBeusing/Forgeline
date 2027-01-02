# Skirmish Opponent

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

<details>
<summary>On this page</summary>

- [Purpose](#purpose)
- [Authority and Knowledge Boundary](#authority-and-knowledge-boundary)
- [Decision Layers](#decision-layers)
- [Strategic State](#strategic-state)
- [Opening and Economy](#opening-and-economy)
- [Expansion](#expansion)
- [Production and Force Composition](#production-and-force-composition)
- [Reconnaissance and Intelligence](#reconnaissance-and-intelligence)
- [Combat Groups and Formations](#combat-groups-and-formations)
- [Defense, Offense, Resupply, and Retreat](#defense-offense-resupply-and-retreat)
  - [Tools of the opponent](#tools-of-the-opponent)
  - [Commanders](#commanders)
  - [Field defences in the way](#field-defences-in-the-way)
- [Configuration](#configuration)
- [Diagnostics](#diagnostics)
- [Headless Validation](#headless-validation)
- [Current Limitations](#current-limitations)
- [Bounded logistics raids](#bounded-logistics-raids)
  - [Executed scenario and acceptance limits](#executed-scenario-and-acceptance-limits)
- [Core progression and production recovery](#core-progression-and-production-recovery)
  - [Reading a blocked decision](#reading-a-blocked-decision)
  - [Delivery and remaining manual work](#delivery-and-remaining-manual-work)
- [Named fair difficulty policies](#named-fair-difficulty-policies)

</details>

## Purpose

The vertical-slice skirmish opponent is a deterministic-friendly strategic controller for the Directorate on the Central Divide battlefield. Its purpose is to exercise the complete Build-Supply-Conquer loop through the same authoritative simulation rules and command paths available to a player.

It is intentionally pragmatic rather than optimal. The controller prioritizes coherent full-match behavior, integration coverage, and recoverability over perfect build orders or tactical prediction.

## Authority and Knowledge Boundary

The opponent does not own alternate economy, movement, combat, or supply state.

- Construction is requested through the normal building command path and consumes real inventory resources.
- Production uses normal production and unit-production requests; priority changes use an ownership-validated unit-production command.
- Automatic resupply configuration uses the same ownership-validated player logistics command as the interactive player path.
- Power consumers and generators use the shared power-network simulation.
- Regional resource movement uses stock policies, logistics routing, Cargo Trucks, and physical inventories.
- Units move through normal navigation, formation, and ground-movement systems.
- Combat intent uses the normal Attack, AttackMove, Retreat, and fire-mission command paths.
- Fuel and Ammunition are real inventory-backed constraints; recovery uses normal battlefield supply.
- Direct entity attacks are allowed only when the faction currently identifies the target through battlefield intelligence.
- Detected contacts may supply a legitimate last-known coordinate but not hidden entity state.
- Without current hostile identification, strategic movement uses public static battlefield sites and map-defined start positions. A map start is not permission to inspect a hidden live Command Core entity or its transform.
- No resource multiplier, free construction, free production, teleportation, hidden target transform, infinite ammunition, infinite fuel, or supply bypass is provided.

Static map geometry, public strategic sites and starts, and the shared ruleset are allowed knowledge. Enemy runtime state must enter decision-making through the faction intelligence snapshot.

## Decision Layers

The full-match opponent preserves four responsibilities without creating parallel gameplay authority:

- **Strategic** chooses the current long-horizon goal: stabilize economy, establish infrastructure, expand, scout, defend, recover, prepare an offensive, or pressure the match objective.
- **Operational** translates that goal into a public-map objective and force-level task such as an expansion site, defensive response, recovery location, reconnaissance route, or offensive pressure point.
- **Tactical** uses normal combat groups, formations, Attack/AttackMove/Retreat, artillery, and supply-support commands against only legitimate intelligence.
- **Unit behavior** remains bounded per-unit tactical decision logic, but Attack, AttackMove, Retreat, and Hold requests are emitted through the same ownership-validated tactical simulation commands as higher-level control rather than writing combat intent directly.

The layer boundary is diagnostic and organizational. Economy, construction, production, logistics, movement, intelligence, combat, supply, and match lifecycle remain owned by their existing simulation systems.

Operational offensive movement is intentionally stable across decision cadences. Units already following the current Attack or AttackMove objective keep their existing combat/movement group; only newly eligible or previously diverted units receive reinforcement commands. Unit behavior may replace that objective to engage a currently identified target inside its configured engagement leash, but a distant detected/identified contact cannot replace an active Strategic/Operational AttackMove or Retreat objective. This prevents readiness/resupply churn from repeatedly rebuilding long-range formation routes while preserving legitimate local tactical reactions.

Forward logistics preserves the same responsibility boundary. A reconnaissance mission starts only when a field-ready Supply Truck is available. The Scout receives its normal AttackMove combat intent, then Scout and escort are submitted together through the existing MoveEntitiesCommand with combat intent preserved, producing one shared formation/navigation route whose pace naturally respects the slower support vehicle. The escort remains reserved while that reconnaissance movement group is active. Offensive admission must therefore find another field-ready Supply Truck, and offensive support selection cannot retarget the reconnaissance escort. Fuel consumption and replenishment remain owned by the normal movement and Battlefield Supply systems; no range or resource shortcut is introduced.

## Strategic State

Each controller stores simulation-owned strategic state:

- Bootstrap
- Recovering
- Expanding
- Mobilizing
- Defending
- Attacking
- Resupplying

The active strategic goal records the current intent, including power establishment, resource security, industrial bootstrap, production capability, expansion, scouting, defense, offensive preparation, attack pressure, and economy/supply recovery.

Strategic decisions run at a configurable low-frequency cadence. All timing uses simulation ticks. The controller's current decision order is critical economy recovery, bootstrap construction, local defense, expansion, force recovery, scouting, and offense. A successful earlier branch prevents a later branch from issuing a strategic objective in that decision. Economy stock and production policies and supply-truck loading are maintained before this branch selection.

Owned-state capture remains active on every opponent tick because critical logistics recovery can legitimately need current production-facility, supply-depot, unit, and pending-request state between strategic decisions. The collections backing that capture are reusable per-controller scratch storage: contents are cleared before refill, stable entity iteration remains authoritative, excessive retained capacity is trimmed, and the scratch state is released when its controller disappears. Intelligence capture plus economy and force assessment are decision-cadence work when development debug capture is disabled. When debug capture is enabled they continue on non-decision ticks so the published debug snapshot remains current rather than silently stale.

## Opening and Economy

The opening plan establishes the minimum industrial chain with real construction costs:

1. Power generation.
2. Ferrous Ore, Volatiles, and Silicates extraction from eligible deposits.
3. Storage.
4. Steel, Fuel, Electronics, and Ammunition processing capability.
5. Logistics capability.
6. Barracks and Vehicle Factory production capability.
7. Battlefield supply and radar capability.

Economy evaluation observes real inventory quantities, power generation/demand, offline consumers, active construction, and production capability. A power shortage raises power construction priority. Recovery is based on actual generating capacity rather than treating four completed plants as a permanent ceiling: when demand still exceeds generation or consumers remain offline, the controller may add bounded reserve capacity up to six plants through normal construction. Raw-resource shortages prioritize missing extractors before discretionary expansion. Extractors and power plants cost ore and silicates themselves. An opponent that has lost the extractor for one of them and has an empty store could build neither again. It then demolishes a storage depot, a logistics hub, an empty supply depot or all power plants but one through the normal command, gets 40 % of the price back like every player, and builds the extractor from it. If the store cannot pay for an extractor and a power plant, the extractor goes first.

An ammunition plant that stands still for lack of material gets Steel and Electronics before research, buildings and tanks if less than 40 Ammunition is stored and a Supply Truck exists. Without this rule the plant came last for good, and no assault could start without a loaded Supply Truck. A Supply Depot with less than 40 Ammunition is supplied first as well once it has 100 Fuel, and so is a barracks that waits for material once the first tanks stand.

The opening belongs to the Cargo Trucks, because every building and every unit waits for material. It lasts until the first scout, tank or artillery piece stands or a second Supply Depot is built, 15 minutes at most, and starts with the third processing plant:

- With fewer than four Cargo Trucks, only the plants that make steel, fuel and electronics and the Vehicle Factory are supplied. The stores of the Command Core and the depots, the ammunition plant and the barracks wait.
- Three Cargo Trucks come before the first Supply Truck, and the fleet then grows to seven before other vehicles are built.

A plant that still holds 120 of its own product gets its material last. The refinery orders up to 480 Volatiles, more than one truck can carry, because every truck drives on its fuel.

After the opening and until its assault force stands, the opponent buys a third Cargo Truck while extractors are full, right after the first Supply Truck and before other vehicles. The Command Core keeps large stocks of raw materials only while a building is planned or Cargo Trucks are missing. Otherwise they go straight to the plants.

Production facilities receive desired-stock programs through the existing production system. Logistics stock targets are applied through the existing stock-policy command so physical distribution remains responsible for moving material. Unit-production refill minima account for the active unit's material costs; stock above a generic minimum is not necessarily sufficient to start that unit. When a logistics-capable factory is below its essential live Cargo Truck fleet target, its Fuel policy reserves two Cargo Truck fuel costs while transports still exist. This prevents the physical logistics fleet from consuming its last recovery path without granting material or bypassing Cargo Truck delivery. The Command Core keeps a protected Steel minimum for construction, but its desired retained target remains below the full strategic reserve so Critical Vehicle Factory demand can draw real surplus when an objective-pressure unit is blocked on Steel.

Faction-wide inventory totals are an assessment, not a substitute for the consuming facility's inputs. Diagnosing NoInput requires comparing each recipe or unit cost with available stock in that facility. A full extractor output and nonempty deposit alongside an empty refinery input indicate a material-flow problem, not proof of deposit exhaustion. Power state is independently authoritative: recorded input shortages do not supersede an active NoPower block reason.

## Expansion

Expansion is considered after bootstrap when the configured economy readiness threshold is met or the economy is raw-resource constrained, provided the force and pending-construction checks permit it.

After the live core assault force is established, the controller evaluates known static expansion sites, requests normal Logistics Hub construction, and can add a nearby contested-resource extractor when construction and placement rules allow it. Unsupported remote hubs are candidates for a nearby Supply Depot. A side builds at most three hubs, wherever they stand, and never more depots than hubs. On a small place every site can lie close to the base, and the opponent would otherwise build one hub after another. Placement is validated by the same building-placement service used for player construction.

Economic buildings are connected to the canonical prototype road corridor through the shared road-access and logistics-registration systems. No remote resource transfer is introduced by the opponent.

## Production and Force Composition

Unit production uses the existing Directorate unit catalog and normal unit-production queues. The current vertical-slice composition can request infantry, Combat Engineers, Machine Gun Teams, Anti-Tank Teams, Mortar Teams, Field Medics, Scout Vehicles, Infantry Fighting Vehicles, Main Battle Tanks, Mobile Artillery, Cargo Trucks, and Supply Trucks.

Desired counts are intentionally simple. Configuration limits queue depth so the controller cannot monopolize a production facility with an unbounded plan. Critical logistics recovery owns the next vehicle-production slot only until the configured minimum Cargo Truck and Supply Truck fleet is restored. Once that floor is satisfied, the vehicle plan first establishes one reconnaissance Scout, then the configured minimum objective-pressure Main Battle Tanks, then one Mobile Artillery unit before optional roster growth. Mature mobile Supply Truck capacity follows physical Supply Depot growth up to three providers after the reconnaissance Scout, configured objective-pressure Main Battle Tanks, and first Mobile Artillery requirement are satisfied. This mobile-support growth is selected before optional Cargo Truck expansion so a mature frontline can recover multiple stranded combat units without changing the critical early Cargo/Supply fleet floors. If later network growth or vehicle loss leaves that mature support target unmet, recovery may reclaim a material-blocked Normal-priority optional vehicle slot through the same unit-production cancellation, priority, and queue commands; the core assault prerequisites and critical Cargo Truck floor still remain ahead of this recovery. Optional Cargo Truck capacity still scales from the physical Supply Depot count afterward. Only factories serving an essential live Cargo deficit retain the additional ordinary input stock for one Cargo Truck replacement before routine non-logistics production is admitted, preventing loss of the final transport fleet from stranding replacement production without granting materials or bypassing transport. Both rules add real produced vehicles only; they do not create transport capacity or Fuel implicitly. If the last reconnaissance Scout is destroyed, reconnaissance reconstitution may cancel a material-blocked Normal-priority vehicle request and enqueue the replacement Scout at High priority through the normal unit-production command path; an already critical logistics recovery still outranks that replacement. Once the configured objective-pressure Main Battle Tank floor is already present, the replacement Scout's physical factory-material stock policies are promoted to Critical until the reconnaissance unit can be produced, preventing a mature force from remaining blind behind routine material demand. When a Main Battle Tank is the active or planned vehicle, its unit-production material policies use Critical logistics priority; routine unit-production refill remains High. This preserves both reconnaissance continuity and the structure-capable assault path under cargo contention without granting resources or bypassing normal production.

Specialists answer what scouts and troops have identified so far, never what merely exists:

| Unit | Number |
|---|---|
| Machine Gun Team | 2, or 3 from six identified infantry units on |
| Anti-Tank Team | one for every two identified armored vehicles, at most 3 |
| Mortar Team | 1 from three identified infantry units or one weapon position or bunker on, 2 from eight or three on |
| Field Medic | 1 |
| Infantry Fighting Vehicle | 2 |

They come once the assault force stands. Before that, they would only take the Steel and Ammunition that the tanks need.

Machine Gun Teams and Anti-Tank Teams do not belong to the attacking group. Each one follows a different group of advancing squads, sets up 40 m behind it, and moves on when the squads are more than 40 m further. Without an advance they stand 80 m in front of the base, facing the enemy. Raids do not take them along.

Before the core assault roster is live, optional growth is deferred: one Scout,
the configured minimum objective-pressure Tanks and one Artillery are established
before requesting a second Scout/Artillery or optional Tanks. The initial infantry
target covers the configured main-force complement and enabled raid/home-defender
requirements; mature infantry growth follows once that core roster exists. An idle
infantry-only facility with no active or planned request disables routine input
refill through the ordinary stock-policy command. An explicit queued request still
receives its paid material policy, with the original active refill amounts. These
are planning and demand changes; production prices, transport and inventory
ownership remain authoritative.

A completed facility or a large army does not establish that its next unit has locally available production inputs or that enough units are currently eligible to attack.

## Reconnaissance and Intelligence

Idle Scout Vehicles prioritize an AttackMove reconnaissance route to a stand-off approach point toward the public opposing Command Core objective. The scout still has to cross the battlefield, enter real sensor range, and obtain identification through the battlefield intelligence system; no contact is synthesized from map knowledge. Because a Scout Vehicle cannot cross all of Central Divide on one tank of Fuel, the reconnaissance advance reuses the same physical forward-support routine as an offensive group: an available loaded Supply Truck follows the scout through normal movement and Battlefield Supply rules. Public expansion, forward-operating, and mining sites remain the fallback scouting route when no opposing objective is configured. Scouts are excluded from the strategic attack candidate set.

Strategic threat and opportunity evaluation consumes FactionIntelligenceSnapshot. Identified contacts may resolve to an entity for a direct Attack command. Detected contacts remain coordinate-level information. Artillery missions use current detected or identified contact keys and are validated again by the authoritative artillery system.

## Combat Groups and Formations

The strategic layer selects eligible owned combat units and issues normal combat commands. Those commands create the existing simulation-owned combat groups and, for movement-oriented orders, normal movement/formation groups.

The opponent reuses combat-group intent and readiness, Line/Column/Compact formation semantics, shared-route formation movement, tactical target coordination, pursuit leashes, and authoritative navigation and locomotion. It does not maintain a parallel combat-group implementation. Matching existing attack orders are retained rather than being recreated unconditionally at every decision.

## Defense, Offense, Resupply, and Retreat

Defense responds to current hostile intelligence inside the configured defensive radius and selects local defenders. Identified threats receive direct Attack intent; other legitimate contacts receive coordinate-based AttackMove intent.

Offensive admission is per candidate, not a comparison against the entire army's average:

- One owned Scout Vehicle is retained as the reconnaissance reserve; additional armed Scout Vehicles may reinforce the offensive group.
- Candidates with readiness data must meet the configured offensive readiness threshold.
- Fuel must meet the higher configured offensive reserve threshold; Ammunition must meet the general resupply threshold.
- At least one owned Supply Truck must be field-ready: not self-resupplying or rescue-assigned, carrying at least half of its Fuel cargo target and one quarter of its Ammunition target, with at least 35% propulsion Fuel when propulsion state is present.
- The remaining candidate set, bounded by MaximumAttackUnits, must contain at least MinimumAttackUnits.
- The eligible attack set must also contain at least MinimumObjectivePressureUnits Main Battle Tanks, ensuring the committed force can actually damage the Command Core instead of relying on infantry/Scout weapons that cannot engage structures.
- An opponent that has already committed to the enemy base and then goes `OffensivePatienceTicks` (three minutes) without an offensive drops the last two conditions. Its economy may have collapsed so far that it never gets another tank or full Supply Truck, and the match would not end. Before the first attack it waits three times as long, and the time only counts while `MinimumAttackUnits` combat units and `MinimumObjectivePressureUnits` Main Battle Tanks exist. Readiness, Fuel and Ammunition of each unit still count.

The stronger Fuel reserve exists because a fraction that is sufficient to trigger normal resupply is not necessarily enough to commit a heavy vehicle across Central Divide and still retain recovery options. Fresh offensive admission therefore still requires the full offensive Fuel reserve, and combat-unit automatic resupply begins at that same threshold. Once a unit already carries an Attack or AttackMove order, a bounded continuation hysteresis permits it to remain part of the operational force down to the higher of the general resupply threshold or 15 percentage points below the initial offensive reserve. Resupply can therefore proceed in parallel without repeatedly dissolving and rebuilding the attack group at the admission boundary; units below the continuation threshold still recover through the normal supply/retreat path. The current implementation allows a candidate without a readiness component through the readiness filter; diagnostics explicitly records HasReadiness so absence cannot be mistaken for a measured full-readiness value. Normal runtime readiness is derived in SnapshotEvents.

When direct hostile identification exists, the opponent may attack that identified entity, prioritizing an identified Command Core. Otherwise it advances only toward public strategic sites on the opponent-facing half of the map rather than reading hidden live enemy state. Reaching that forward waypoint commits the Operational layer to the deeper public opposing start position; that commitment is retained across later readiness/resupply membership changes instead of being recomputed from a changing eligible-force centroid. This brings the force into normal reconnaissance range so the battlefield-intelligence system can identify the Command Core and hand control to the direct Attack path.

Individual low-readiness or low-supply units receive normal retreat/recovery behavior. Existing real ResupplyOrders are not replaced with a new strategic retreat. Before the Operational layer has committed to the deep opposing objective, strategic retreat retains the stable home-near recovery behavior used during force buildup. After `DeepOffensiveCommitted`, units that need a strategic retreat reuse the shared `RetreatRecoveryPlanner`, so the recovery destination is selected from owned repair/supply providers relative to the affected force instead of forcing a return to the rear. The resulting movement still uses the normal Retreat command, formation routing, Fuel consumption, and provider rules. Force-wide Resupplying is narrower than the presence of any degraded unit: it requires an established attack force, an active resupply order, and the configured aggregate/all-units recovery condition. Consequently, PrepareOffensive with no active resupply order must not be interpreted as proof of either adequate supply or a particular supply-system defect.

Automatic resupply policy remains attached to units. Only BattlefieldSupplySystem transfers Fuel or Ammunition. A recipient unable to afford the trip to a provider can instead receive a Supply Truck rescue, subject to separate propulsion/cargo checks and actual route-budget validation. Cargo Trucks use a conservative 55% self-refuel threshold because regional delivery is their primary task; Supply Trucks use a lower 35% propulsion threshold so a field-support provider does not repeatedly make itself unavailable while a supported force still has a viable rescue need. Supply-cargo staging is evaluated separately: a free Supply Truck below the same 50% Fuel-cargo reserve required for offensive admission returns to a legitimate owned loading source before the force commits, avoiding a PrepareOffensive deadlock between loading and admission thresholds. Loading-source selection compares operational Supply Depots with the owned Command Core and uses the nearest source that currently holds a needed resource; an existing loading route is retained only while it still targets that selected source, so a depleted truck does not stay committed to a farther depot after a closer stocked source becomes preferable. Rescue cancellation and supply-loading movement stops use the ownership-validated StopMovementCommand rather than direct movement-state mutation.

An available loaded Supply Truck follows the current offensive centroid as mobile support. Offense does not begin without such a field-ready provider, so strategic preparation cannot knowingly launch a force into a deep objective with no physical Fuel/Ammunition support path. See [Battlefield Supply](BattlefieldSupply.md).

Mobile Artillery receives fire missions only from current detected or identified contacts and respects a configurable firing-decision cadence.

### Shots at buildings

Buildings see nothing, so a tank can fire at them from outside the sight of all troops. The opponent notices that as the player does: `BuildingAlarm` remembers for 30 seconds which of its buildings was shot at last, but not who fired. Without an enemy in sight near the base, the defenders go there and 60 m past it, and support teams set up 110 m behind that place. Buildings farther than `DefensiveRadiusMeters` from the headquarters, aircraft and artillery raise no alarm, because nobody would find anything there.

### Tools of the opponent

The opponent may use what the player can use, at the same costs. `OpponentTools` has one switch per tool, and every tool has its own limit per decision:

| Tool | When | Limit |
|---|---|---|
| `SupportTeams` | Machine Gun and Anti-Tank Teams set up 40 m behind the line | a new post only after 40 m |
| `HoldHouses` | a squad under fire has a house, bunker or own building within 55 m and the enemy is more than 45 m from it | two orders, four squads inside |
| `AssaultHouses` | an identified enemy sits in a house and three fit squads are within 110 m | one house at a time |
| `SuppressiveFire` | a contact without a name, or infantry that went out of sight less than 10 s ago | two teams |
| `Mortars` | a current contact in range that is not known to be a vehicle or building | three rounds per target |
| `Smoke` | a squad is suppressed on open ground 70 to 260 m from the enemy | one place, 60 m apart |
| `FieldDefences` | the assault force stands, and for everything that costs Steel two Mobile Artillery exist and 300 Steel is left over | two unfinished pieces |
| `Transports` | squads have a long way ahead ([fighting vehicles](CombatOrdersAndReadiness.md#infantry-fighting-vehicle)) | two vehicles |
| `Care` | a decimated squad is near a place with material, and a medic follows the troops | |
| `SaveVeterans` | a unit with the rank of a veteran is damaged | leaves the fight earlier |
| `HuntGuns` | an identified Mobile Artillery was seen less than a minute ago within 900 m of the base | the three nearest vehicles |
| `SpecialUnits` | the main force and its artillery stand, and a [task](#special-units) needs a unit of its own | one or two units for each task |
| `Drones` | a Drone Team and an identified vehicle or gun within 850 m | one team for each target, two or three teams |
| `AirLift` | troops far from every depot lack fuel or ammunition, or a known building, bridge or gun behind the front has hardly any guards | two transport helicopters |
| `AirAttacks` | [an attack from the air](#attacks-from-the-air) is worth more than it will probably cost | four gunships, three aircraft of each kind |
| `AirDefence` | an aircraft was seen or heard in the last five minutes ([air defence](#air-defence)) | nine units, two positions, 40 % of the army |
| `EarlyAirDefence` | ten minutes have passed and the main force stands | one unit, 12 % of the army |

Shells, smoke and suppressive fire stay 35 m away from the opponent's own troops. A squad stays in a house for at least 10 s, and steps out toward the base when it is calm.

Field defences form one line 90 to 210 m in front of the base on the side of the enemy: four trenches, wire in front of them, a weapon position and a bunker. Contacts on another side get a second line. Against aircraft it builds an [Air-Defence Position](#air-defence) at its base, and it attacks and shells one that it has identified. Nothing is built on roads or in front of loading docks. Engineers build. Without an engineer the opponent plans nothing that costs material and gives up sites that nobody has begun, because they keep back steel that a factory needs. Squads that have not left yet only dig themselves when a known enemy is within 700 m of the base, otherwise they would be missing in the attack.

Artillery decides more matches than anything else. So Machine Gun and Anti-Tank Teams, mortars and medics are only trained once two Mobile Artillery exist or are in production.

Tanks near the base are the exception, because rifles do nothing to them. As long as it has identified more armoured vehicles within 900 m of its headquarters in the last five minutes than it has tanks, Anti-Tank Teams and Missile Carriers together, up to four, it orders an Anti-Tank Team in the barracks and a Missile Carrier in the vehicle factory before anything else except the trucks that it cannot do without. If Mechanized Systems is still missing, it researches this even while its base is threatened.

Every decision reads faction knowledge only. `CaptureToolUses` counts how often a tool was used and gives the reason of the last time. The reason never names an enemy or a place. The counts are for reports, no decision reads them, and they are not part of a save.

### Special units

Squads, tanks, artillery and trucks form the main force. Once a scout, a tank and two Mobile Artillery exist or are in production, the opponent also orders units for single tasks. A barracks trains two support teams before that:

| Task | When | Units | What they do |
|---|---|---|---|
| Watch the front | always | one Recon Team | goes 90 m ahead of the line, hides and marks targets |
| Hunt tanks | two identified armored vehicles, a second one from five | Missile Carrier | fires from 60 m behind the line, then finds its next place itself |
| Close assault | four identified squads or a strongpoint | two Assault Squads | go first when a house is stormed |
| Raid supply | raids are allowed | Patrol Vehicle or Light Tank | drive the raids, so the main tanks stay with the attack |
| Reinforce | six squads | one Troop Truck | brings squads close to the front, 320 m from the goal |
| Shoot from far away | four identified squads | one Marksman Team | sets up behind the line with the other teams |
| Break strongpoints | two identified weapon positions or bunkers | one Assault Tank | opens the way for the others. The opponent researches Heavy Armour for it first |

If several units fit a task, the results of the [unit duels](UnitDuels.md) decide. The opponent takes the cheapest unit that wins at least 55 % of its battles against the enemies it knows. If there is none, it takes the best one. For raids, trucks count as known enemies. In the same way it chooses between the Infantry Fighting Vehicle and the Armoured Carrier for the squads of an attack. `UnitMatchups` reads the table that lies below the evidence. A new unit with one of these roles is therefore used without a change to the opponent.

An order needs one and a half times its price in the stores, for every resource. Without Electronics the opponent goes on with its main force.

The material of an Assault Tank takes minutes to arrive at the factory. A lost Main Battle Tank does not push it out of production, because it does the same work. A truck that is badly needed still goes first. The Assault Tank then goes back into the queue in place of a waiting battle tank.

Two or more tasks are open most of the time. What the commander prefers comes first, gets one more unit and does not wait for the second gun. `CaptureUnitChoices` says how often each unit was ordered and why. The reason names the kind of task and never an enemy or a place.

### Attacks from the air

Once the main force and its first Mobile Artillery stand, the opponent also goes into the air. It pays for everything like the player. One gunship costs as much as fourteen squads, so aircraft only come from what is left over:

- **Troops first:** it orders the next air unit only while more units stand on the ground than it needs for an attack.
- **Trucks first:** Drone Teams need four Cargo Trucks, and the second Mobile Artillery or the second Logistics Hub. The first helicopter needs six trucks. It builds these trucks as soon as it has the troops to spare.

Then it takes one step after the other:

1. **Research:** Unmanned Systems and Rotor Flight, after the Helipad Air Assault, and after the first gunship Jet Power. Without level ground for an [airfield](Airfield.md) near the base it leaves Jet Power out.
2. **Buildings:** one Helipad, and one airfield after the first helicopter. Each of them raises the number of Cargo Trucks by one. Material for the first unit comes before everything else, the stock for refuelling follows once something flies. When less than half of that stock is left, fuel, ammunition and steel for repairs come first again.
3. **Units:** two or three Drone Teams, a gunship first and then one transport helicopter for every two gunships, and ground-attack aircraft and fighters in turns. At most 40 % of the value of the army flies. The first one of each kind is always allowed.

| Task | Units | Target |
|---|---|---|
| Drones | Drone Team | the vehicle that is worth most, with few others and no known air defence or jammer next to it. Artillery, launchers and Supply Trucks count more |
| Breakthrough | gunships | enemies within 450 m of an own building come first, then whatever is worth most |
| Strike | two ground-attack aircraft | located launchers and guns, weapon positions, bunkers, industry, and bridges with at least three enemies on them |
| Escort and patrol | fighters | fly with a strike while the enemy has aircraft, and meet aircraft that are known |
| Landing | transport helicopter with two or three squads | a building, bridge or gun more than 500 m from home with at most one known guard. Four squads always stay at home |
| Supply flight | transport helicopter | troops more than 260 m away from the base and every depot that have less than 45 % fuel or ammunition |

- **Value against danger:** a target counts with its price. Known weapons that reach it give the probable losses. Gunships fire from 200 m away, so only weapons with that reach count against them. Both together with the distance decide, and nobody flies when the losses would be higher.
- **The way:** aircraft choose their way [around known air defence](AirFlights.md) themselves. Gunships fly one detour of up to 900 m. Transport helicopters only start when the straight way is free.
- **Breaking off:** a task ends when it has cost more than its target is worth, or when air defence turns up that changes the sum. For five minutes the same kind of unit then leaves this place alone, so the opponent tries another target or other units.
- **Half empty:** a base without fuel or ammunition lets a helicopter go with what it has. Every 20 seconds the opponent asks again whether a delivery has come. From 45 % fuel on it takes the next task.
- **Waiting:** the longer a unit stands around with full tanks, the less it asks for. After two and a half minutes it flies a patrol over the own front.
- **Heavy damage:** below 35 % health an aircraft stays at the base until it is repaired. Repairs need steel. When all trucks are busy with other urgent deliveries, this can take many minutes.

Only contacts of the own side count, and every start leaves a reason in `CaptureToolUses`. The rules are in `SkirmishAirForce.cs` and `SkirmishAirTasks.cs`, and the tasks are part of the match, so saves and replays continue them.

`OpponentAirSeriesTests` plays whole matches, both sides with air units or only one of them. It only runs when `FORGELINE_AIR_SERIES` names the seeds. So that the late phase comes within 75 minutes of match time, both sides start with three times the stock, finished research and six more Cargo Trucks, and attack for the first time with 14 units.

### Air defence

The opponent reacts to aircraft that it has seen or heard. For five minutes, an identified helicopter or plane counts three, a drone one and an unidentified contact two. The sum gives the number of units against aircraft: one, and one more for every two points, at most nine.

These orders go before everything except the trucks that keep the economy alive. The opponent takes the kind it has the fewest of: Air-Defence Teams from the barracks, Flak Tanks and Air-Defence Launchers from the factory. Every launcher needs two others that protect it.

| Situation | Largest share of air defence in the value of the army |
|---|---|
| no aircraft known | 12 % |
| aircraft known | 40 % |
| almost only aircraft known | 60 % |

"Almost only aircraft" means that the points for aircraft are more than three times the number of known squads and vehicles on the ground. Aircraft hold no ground, and waiting only costs trucks and extractors. So against such an enemy the opponent changes more:

- Two units are enough for an attack, and it goes straight to the enemy base. Otherwise a tank has to reach the public site on the way first, and helicopters destroy exactly the tanks.
- The attack does not wait for forward supply. The trucks supply the home depots and the one forward depot closest to the way of the attack. Instead of supplying the others they carry ore and steel.
- It wants two more cargo trucks.

Teams see only what is close, and flares fool their missiles. So the opponent stops at three teams until it has two Flak Tanks and a launcher, as long as it can build them.

| Unit | Place |
|---|---|
| Launchers and every second Flak Tank or team | at the factories first, then at the extractors, the depots, the industry and the headquarters |
| The other Flak Tanks, and against almost only aircraft also half of the teams | 30 m behind the line |
| Jammers | 90 m behind the line, switched on while drones are known |
| Air-Defence Positions | at the first two of the places that are guarded |

If the last aircraft came within 1,200 m of the headquarters, the guards stand 120 m out on that side. They never wait in the loading dock of a building. Helicopters fire from farther away than most guards see. So teams and Flak Tanks that are within 800 m of an aircraft in sight drive toward it until 170 m are left, but not farther than 500 m from the headquarters.

A launcher that aircraft nearby can locate moves 110 m to the side, but not before it has stood for 45 s. With two known drones the opponent researches Unmanned Systems and orders a jammer.

Standard and Hard also build one unit before the first contact. That happens after ten minutes, once the main force stands. The time is the same in every match and does not depend on what the enemy builds. Easy only reacts.

Only faction knowledge counts here too. An aircraft that nobody has seen or heard changes no decision. Contacts in the air are no target for assaults, artillery or field defences.

### Trucks without a destination

A truck whose destination was destroyed on the way takes its load to the nearest own building with room for it. This holds for every player.

### Commanders

A commander is a style on top of the difficulty. `OpponentCommanders` holds one validated `SkirmishCommanderPolicy` for each of them. The reaction time, the production queue and the tools stay those of the difficulty.

| Commander | Style | Differences |
|---|---|---|
| `Hammer` | gathers a large armored force | three more tanks, waits for 12 fit units, few raids, an assault tank |
| `Fox` | raids and flanks | two more squads, the largest supporting group, raids twice as often and further away, more raiders and recon teams |
| `Wall` | fortifies and wears down | digs in before the full force and its artillery stand, with less Steel and with all squads at home, one more artillery and support team, few raids, missile carriers and marksmen |
| `Foreman` | economy first, strong late | one more Cargo Truck, expands earlier, two more tanks, waits for 14 fit units, no raids, more troop trucks and assault squads |

`New Game` offers all four and `RANDOM`, which is the default. Random draws from the seed, so the same seed always sends the same commander. The choice belongs to the match settings, so saves, replays and restarts keep it. The report after the match names the enemy commander, not before.

A commander with a larger force gathers near the base, out of sight of the enemy. After `OffensivePatienceTicks` the usual number is enough, so that heavy losses cannot stop the attacks for good.

Every commander attacks from two directions once enough units leave together. The supporting group passes a known site at least 260 m beside the direct way, then goes for the enemy base like the others. Tanks and artillery always stay with the main group, which is also the larger one. `CaptureAttackDirections` gives the number of directions for reports.

### Field defences in the way

The opponent can also deal with field defences of others. Its route search leads around walls and weapon positions, and trenches do not stop it. Only when no route is left does the attack force open one:

1. `FortificationBreachPlanner` looks for the way to the objective that has to break through the fewest field defences of other players. A detour of up to 64 cells is preferred to one more obstacle.
2. The force moves to the last place it can still reach. Main Battle Tanks attack the obstacle once it is identified and in range. The other units cover them.
3. When the obstacle is destroyed, the force goes on. If the next wall is also in the way, it starts again.

Tank traps count like walls, but only for vehicles. Wire does not stop an attack.

The opponent also clears wire and mines that it has found within 150 m of its troops. It sends the nearest Combat Engineer within 400 m that is not in a fight, one for each line. It has to find mines like every other player, and its troops do not avoid them.

A force without Main Battle Tanks cannot break through, because its weapons do not damage walls. Identified trenches and walls do not count as enemy forces and are no targets for artillery.

## Configuration

SkirmishOpponentConfiguration exposes behavior tuning without direct simulation advantages:

- reaction cadence and aggression;
- expansion, offensive readiness, offensive Fuel reserve, retreat, and resupply thresholds;
- minimum and maximum attack-group size plus the minimum structure-pressure component;
- maximum queued units per production facility;
- defensive radius and objective-pressure pursuit leash;
- artillery decision cadence.

Configuration changes decision frequency and thresholds only. It does not modify resource income, construction cost, production speed, unit statistics, sensing, weapon performance, Fuel, Ammunition, or supply rules.

## Diagnostics

SkirmishOpponentDebugReadModel exposes observation-only development data: strategic state, active goal, economy health, power generation/demand, force composition, average readiness, current/known hostile contacts, selected public strategic objective, operational objective, active combat-group objective, force supply requirement, retreat reason, and decision tick/count.

The group projection is copied from the authoritative CombatGroupIntent and surviving CombatGroupMember state. Supply and retreat diagnostics are derived from real unit readiness, resupply, and repair/recovery state rather than from a second planning model.

The F2 world-debug view draws opponent home/objective markers, active group destination, and compact strategic/operational/supply/retreat labels. Visualization is presentation-only and never feeds decisions back into simulation.

Headless runs with a diagnostics output additionally attach SkirmishProgressionDiagnostics at the end of AiDecisions. Its snapshots record the selected strategic branch, eligible attacker count and exclusions, unit readiness and current order state, consuming-facility material shortages, provider cargo versus propulsion Fuel, industrial processing/extraction state, and bounded transport inventories, reservations, and movement intent.

The observer retains 128 history entries: the first 32 and a rolling 96-entry tail. First loss of the minimum eligible attacker count is retained separately as a before/after pair for each player, along with the latest decision. Each detailed category has a fixed bound and omission counts. Transition history is sampled at decision boundaries, not emitted every simulation tick. See [Diagnostics and Performance](DiagnosticsAndPerformance.md) for phase timing, sidecar names, retention, and interpretation.

A first eligibility loss identifies the immediate admission mechanism, not necessarily the underlying bug. Follow the resource's extraction, processing, transport, provider assignment, and physical transfer path before changing behavior. Cumulative successful cargo deliveries do not prove that currently assigned trucks are making progress.

## Headless Validation

MatchRuntime is the reusable game composition for the Central Divide simulation stack without graphics. SkirmishScenarioHarness is a thin test wrapper rather than a duplicate composition.

Deterministic scenarios cover symmetric authoritative starts, power and raw-resource recovery through normal construction, intelligence authorization for direct combat targets, same-seed strategic progression, and bounded Build-Supply-Conquer progression through bootstrap, expansion, reconnaissance, logistics movement, and combat-group formation.

Focused deterministic scenarios and bounded strategic progression belong in the normal test suite. CI additionally runs the explicit **Two-opponent full-match validation**: one fresh validation-profile match, two computer-controlled participants, seed 2026, an 80,000-tick ceiling, and `--require-terminal`. The gate fails unless normal Command Core gameplay produces a match result and the ordinary lifecycle reaches Completed. Its diagnostics are written to `artifacts/opponent-full-match.json`.

Forced-objective lifecycle tests verify objective handling only; they are not evidence of a naturally completed match.

Repeated multi-match soak uses the same runtime through build/Run-MatchSoak.ps1 or the manually dispatched soak workflow and remains separate from hardware-sensitive PR timing gates. Inspect every requested match, retain failing outcomes, and record the seed sequence. A successful seed or a passing unit suite alone does not establish general gameplay balance or universal termination.

The normal gameplay profile keeps the product-facing starting stock, default strategic-controller settings, and interactive navigation resolution. The validation profile intentionally uses accelerated resources, asymmetric attacker/defender pacing, and a coarser navigation grid for bounded coverage. Those values are not gameplay balance values. Failed progression must not be hidden by reducing attack thresholds, removing resource costs, forcing a match result, or weakening the terminal gate.

## Current Limitations

The first opponent deliberately does not include build-order search or economic optimization, opponent modeling, diplomacy, doctrine variants, learned behavior, dynamic difficulty, deception planning, advanced multi-front force allocation, persistent named task forces across strategic replans, predictive artillery against stale contacts, or campaign scripting.

These are future strategy-layer capabilities and must preserve the same knowledge and authority boundaries if added.

## Bounded logistics raids

A separate raid intent runs on the existing strategic reaction cadence after
necessary economy, bootstrap, base-defense and force-recovery decisions, before
free units are assigned to reconnaissance or the main offensive. Each controller
can own one raid of two or three units. Ready idle home defenders are retained
inside a configurable 260 m home radius (two by default). When an idle force can
already meet the existing main-offensive size and structure-pressure floor, that
force is reserved before lending surplus units. The five-unit offensive minimum,
structure-capable minimum and forward-supply admission remain unchanged. Scouts,
Cargo Trucks and Supply Trucks are excluded from raid membership.

Selection consumes the faction's copied knowledge rather than searching hostile
world state. A persisted cursor rotates through at most 32 candidate contacts per
decision. Only current identified contacts can resolve an entity: full entity
index and generation must still match. Exposed Cargo/Supply Trucks rank first,
then Storage/Supply Depots, Power Plants and processing, ammunition and unit-production plants.
Equal scores use distance from home, then full stable identity. Enemy inventories,
queued recipes and economic contents are never inspected. Known nearby defense
is assessed from all current identified contacts already in that same knowledge
snapshot, so a guard outside the candidate window is not silently ignored.
A known tank/artillery weighs three, another armed unit one; the initial admitted
threat ceiling is one within 160 m.

Admission checks real navigation outward and back for each unit's movement
capabilities, available unreserved fuel, weapon effectiveness against the target
class, ammunition and readiness. The initial fuel requirement is route length
times normal consumption times 1.25, plus 15% of fuel capacity; six shots and
0.65 readiness are required. A missing route or reserve postpones the raid.
Rifles may raid light vehicles but cannot qualify as structure attackers.
No inventory, fuel, ammunition, readiness or damage is created by this planner.

Approach uses ordinary AttackMove, an identified in-range target uses Attack,
and loss of identification permits only an AttackMove to the stored last known
point for up to 80 ticks. Hidden transforms cannot update that point. A 120 m
target-anchor leash bounds pursuit. Stronger known defense, lost routes, too few
survivors, ammunition/readiness loss or inadequate return fuel cause normal
Retreat or HoldPosition plus the existing nearest-provider resupply path.
A raid never clears a replacement command whose combat-group identity has
changed. Base defense can stop the orders still owned by the raid and take over.

The initial intent budget is 1,200 ticks, including search/return/resupply.
An expiry-only tick check enforces the deadline between strategic decisions
without capturing faction knowledge or selecting targets. Expansion decisions
also advance raids.
Expiry releases the strategic intent with a normal retreat/hold order still
valid; the existing tactical lifecycle owns completion of that return.
Completion starts a stable-tick cooldown of 600 ticks. These values are
configurable gameplay starting points, not guarantees about when a raid wins or
when a natural match first exposes a target. Repeated decisions retain a valid
group and only replace its command for a meaningful phase/destination change.

Local tactical behavior on computer-controlled units defers identified logistics
targets and unidentified contacts outside the configured home-defense perimeter
to strategic planning. Ordinary combat with known armed contacts and immediate
weapon acquisition remain available. Active raid members temporarily leave the
local decision behavior so it cannot replace their group each tick; automatic
supply policies and ordinary combat execution remain active. Disabling raids or
using the legacy constructor without navigation/weapons preserves the previous
local policy.

The existing strategic debug read model includes the raid phase, target/contact,
members/group, admission reason, stored/ordered positions, stable timestamps and
candidate count. Authoritative state schema **7** includes raid intent/cursor and
the tactical delegation fields. Envelope 1 and payload 6 remain unchanged.
Older authoritative checkpoints (including schema 6) are explicitly rejected;
there is no silent reinterpretation. Candidate lists and debug caches are derived.
Save/replay reconstructs ordinary commands and the original opponent configuration.

### Executed scenario and acceptance limits

The headless raid scene uses Gameplay/Standard stock, seed 2026, normal catalogs,
construction, production, logistics, sensors, movement, ammunition, damage and
destruction. It waits for three Rifle Squads to be produced through the normal
opponent/economy pipeline. The authored scene places the player's two existing
Cargo Trucks 600 m east of the opposing core and loads 20 Fuel each by transfer
from that player's finite starting inventory. It adds no vehicles or resources.
Recorded tactical commands move the existing observer, stop it, and expose the
trucks. Its defense radius is explicitly set to 180 m to separate a short-range
raid from base defense; the gameplay default remains 520 m. Main-offensive
requirements, costs, weapons, supply rates and raid defaults are unchanged.

In the unprotected run the selected loaded truck is destroyed through normal
combat and its cargo inventory is removed. In the same-seed counterplay run,
a recorded player movement reroutes that target; vehicle and all 20 Fuel survive.
Both runs advance 1,200 ticks after admission and leave the match running.
This demonstrates bounded logistics loss and counterplay, not a claimed
production-throughput measurement or guaranteed timing in the default deployment.

An active raid also reconstructs through serialized Save and Replay with equal
complete authoritative hashes and continued states at increments 0, 1, 7 and 24
ticks. Focused cases cover missing/detected-only intelligence, incompatible
weapons, return fuel, empty ammunition, known guards, pursuit, target-generation
loss, route changes, command replacement, cooldown and stable same-seed intent.
The required CI job runs the raid group independently before the complete suite.
A separate timer regression uses a 40-tick reaction cadence and a three-tick
intent budget to prove expiry before the next strategy decision; these validation
parameters do not replace the normal gameplay defaults.

Full final-head CI and natural terminal-match results are recorded in the PR.
Native raid visibility, group readability, pursuit/return feel and player
counterplay still require human Windows/D3D12 acceptance. Physical conveyor
qualification remains tracked in #310; the unchanged gameplay texture-budget
blocker is #344. WARP, physical GPU performance and human inspection are separate
evidence classes; the headless scene does not replace them.

## Core progression and production recovery

The progression correction starts from master `89086e68` (0.1.487) after
the earlier research, logistics and full-match work was integrated. It preserves
the existing controller, physical production, movement and supply systems.

Critical Cargo recovery uses `ResolveEssentialCargoFleetTarget`, the existing
configured/depot hauling floor. Processing-industry growth and expansion
headroom are optional fleet goals after the live Scout, configured tank minimum
and first artillery exist. A healthy essential fleet no longer adds an imaginary
Cargo replacement to every factory refill minimum. Actual Cargo losses restore
the reserve and use the normal High-priority recovery path. A missing Supply
Truck may release an unpaid High Cargo request once the essential live hauling
floor is healthy. Running/paid work continues.

The former Scout recovery path also restores missing core tanks and the first
unlocked artillery. An existing matching request is promoted, not duplicated.
An unpaid Normal request may be cancelled through the existing owner-validated
command to free the active slot; an obsolete High core-role request may yield
only after its live role is satisfied. The ordinary goal calculation retries
cancelled optional work when the core force has recovered. Optional Combat
Engineer production also waits for that core force. Supply deficits and
losses keep the existing critical recovery precedence.

Optional hub/depot expansion waits for that same live core assault force, so
its construction cannot repeatedly spend partial deliveries before necessary
research and units exist. Power, missing raw extraction and bootstrap industry
remain on the existing higher-priority paths. Attack admission, retreat/recovery,
reconnaissance escort handoff and deep-offensive commitment are unchanged;
restored units re-enter those existing planners on the next normal decision.

Research and construction share the definition of active unpaid factory inputs.
InventoryStore availability already excludes paid reservations. Such reservations
are not charged again by the budget calculation. New research retains its normal
Cargo/Supply replacement reserve and must be payable from one real owned source.
Needed Mechanized Systems precedes optional Sensor Fusion.

### Reading a blocked decision

The copied research diagnostic records source, resource, research cost, available
quantity, paid reserved quantity, active unpaid unit input, replacement reserve
and aggregate available budget after unpaid inputs. `ProductionInputs` means
the selected source would consume a live unit's unpaid inputs; `ProductionReserve`
means the remaining player budget is insufficient after those commitments.
`Requirements/MissingMaterials` remains an actual source shortage. Active research
continues to report its real research-system block even during other priorities.

The existing `--diagnostics-output` progression sidecar includes `Research`
alongside bounded production, industry, provider and transport details.
Research reason/technology/block transitions participate in its existing
128-entry bounded history; source details retain scalar values rather than
unbounded per-tick arrays. Debug observations never become inventory authority.

### Delivery and remaining manual work

Authoritative schema **10** explicitly rejects older deterministic ordering.
Envelope 1 and payload 8 are retained. No authoritative component or command
codec is added; research diagnostics and progression histories are derived.
See [Technology progression](TechnologyProgression.md) and
[recovery compatibility](SaveLoadReplayAndRecovery.md#opponent-progression-compatibility).

No tests were created, modified or executed, and no smoke, benchmark, headless,
native qualification, CI dispatch or rerun was started for this correction.
Product compilation is still outstanding: the connected content interface has no
compiler and the available local checkout lacks the current master object.
No build or behavioral success is claimed.

Manual review must follow the normal-profile research payment into Mechanized
Systems and physical artillery, then destroy core/logistics units and inspect
real reconstitution, restored supply and renewed attack commands. Separately
inspect an unmodified seed-2026 validation-profile match through the existing
80,000-tick terminal bound. Costs, initial resources, deadlines and victory rules
have not changed.

Baseline CI run 40407552138 fails the existing normal-research assertion at
TechnologyNormalMatchTests line 49. Its reported stock/force totals stop changing
around tick 30,000. That establishes stagnation, not the truck's physical cause.
If it persists, the concrete follow-up is to identify the first stationary paid
cargo job in the transport history and distinguish drive Fuel, docking/queue
ownership, navigation failure, source shortage and destination capacity. No
cargo-motion change or guaranteed natural victory is claimed by this scheduling
correction. User acceptance remains pending.

## Named fair difficulty policies

Easy, Standard and Hard are optional validated policies over the existing strategic/raid configuration. Standard preserves the Gameplay default; all levels retain real costs, physical supply, legal faction intelligence and current target identification. Game hosts select them without changing the shared runner or player UI. Optional copied decision causes appear in existing headless qualification diagnostics. See [profile values, counterplay and reproduction](FairOpponentDifficulty.md) and [executed qualification](OpponentDifficultyQualification.md).
