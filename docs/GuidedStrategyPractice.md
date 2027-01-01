# Guided strategy practice

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

Choose an optional **Practice** scenario in New Game. Central Divide remains the first selection and starts normal skirmish immediately. Practice uses the registered compiled Central Divide terrain and current assets, with two human participants and no strategic opponent automation.

| Scenario key | Completed-tick outcomes |
| --- | --- |
| practice.command-recon.v1 | Move the Scout at least 20 m; identify the stationary training opponent through owned sensors; apply actual damage. |
| practice.build-production.v1 | Complete a generating Power Plant; complete a Smelter; complete a real Steel production cycle. |
| practice.supply-recovery.v1 | Deliver Ferrous Ore by conveyor into a Smelter; complete a later processing cycle in that same Smelter; physically load the authored Supply Truck; transfer battlefield ammunition into the authored squad. |
| practice.transport-assault.v1 | Put the Assault Squad into the Troop Truck; drive it within 160 m of the training area; let it get out there; damage the enemy squad with the Assault Squad itself. |
| practice.air-defence-drones.v1 | Send the drone of the Recon Team 100 m away from it; identify the enemy helicopter with owned sensors; take the link of the enemy drone with the Jamming Vehicle; damage the helicopter. |
| practice.helicopters-flights.v1 | Fly the Gunship 200 m; damage a tank with it; have it served on an owned pad after that; damage a tank with the Ground-Attack Aircraft. |

Hints explain the next step and why an outcome counts. Read, Later, Next and hiding guidance never complete an objective. Existing binding prompts and card pagination apply. Pause offers **Retry practice** and **Skip practice / Menu**. Retry creates a fresh session using the lesson settings. Returning to the menu permits normal skirmish selection.

## Normal commands and finite setup

Practice starts with standard finite stock, with Steel set to 1,800. The lesson about aircraft starts with 2,600 Steel and 1,500 Electronics, because a pad and an airfield cost more. There are no recurring grants, free transfers, instant construction or altered weapon rules. Industry setup purchases one Extractor. Supply setup purchases two Power Plants, an Extractor and a Smelter through ordinary placement, payment and construction. Their construction takes normal simulation time. Placement or funding failure produces an explicit retry explanation.

For Command & Recon, select the Scout and move east along the road towards the public training area at X 1020, Z 1536. Attack Move can establish contact and engage. The stationary training opponent holds fire; normal fog of war, range and ammunition rules apply.

For Industry, build working power and a Smelter, then use Logistics / Inputs to arrange Ore delivery with Cargo or a compatible conveyor. Existing starting Steel cannot confirm production.

For Supply Recovery, wait for setup construction and connect Extractor output to Smelter input using the normal conveyor tool. A later cycle must occur in that receiving Smelter. Request supply for the empty Supply Truck at the Core. Wait until it finishes leaving the loading bay, then move it near the Rifle Squad east of the Core and request squad resupply. The squad starts empty with automatic recovery disabled so it waits for the player's mobile supply plan. Recovering that squad directly from a fixed provider produces a retry explanation: this lesson requires the physical mobile leg. Local conveyor processing and battlefield truck delivery are separate objectives.

For Transport & Assault, select the Assault Squad and right-click the Troop Truck. Drive the truck towards X 1020, Z 1536, choose **Get out there** in its ring and attack the enemy squad from close range.

For Air Defence & Drones, choose **Send drone** in the ring of the Recon Team and send the drone to the training area. An enemy helicopter stands there, and an enemy team keeps a drone over it. Drive the Jamming Vehicle there, stop and choose **Jam links**. Then bring the Flak Tank and the Air-Defence Team into range. Nothing of the enemy fires. If the enemy recon team is destroyed before its drone was jammed, the lesson fails with an explanation.

For Helicopters & Flights, the setup builds an airfield, a pad and two Power Plants for the usual price and in the usual time. The research for them is done. Fly the Gunship east, right-click a tank, and request supplies to send it to the pad. When the airfield is finished, give the Ground-Attack Aircraft the order **Strike** on a tank.

`PracticeScenarioTests` completes every lesson with the commands that the mouse and the keyboard send.

Owned critical unit/Core loss, setup rejection or observation overflow fails explicitly. Failure never grants a completed objective; Retry restores the authored initial state.

## Save, replay and headless

Save payload 12 optionally carries PracticeProgress. Practice saves require matching lesson/version/player/tick, bounded timestamps and a consistent status. Restore reconstructs the registered fixture and recorded commands, then compares derived progress; corrupt or divergent progress is rejected. Replay reconstructs the same observer. Envelope 1 and authoritative schema 18 remain unchanged; older ordinary skirmish saves retain their existing compatibility path.

Headless accepts the six scenario keys through --scenario. Existing --telemetry-output includes the copied optional Practice snapshot. Ordinary match telemetry omits it.

See [the observation contract](adr/BoundedGuidedPractice.md). Native authored-card captures and actual command walkthroughs qualify different boundaries; screenshots alone do not establish objective completion.
