using System.Diagnostics;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

/// <summary>Whole matches between two hard opponents, for the numbers in the documentation. They run only on demand.</summary>
public sealed class OpponentAirSeriesTests
{
    private const OpponentTools Air = OpponentTools.Drones | OpponentTools.AirLift | OpponentTools.AirAttacks;

    /// <summary><c>FORGELINE_AIR_SERIES</c> names the seeds, such as <c>1-20</c>, and <c>FORGELINE_AIR_SERIES_MODE</c> who has air units: <c>both</c>, <c>one</c> or <c>none</c>.</summary>
    [Fact]
    public void AMatchSeriesShowsHowOftenAirUnitsFightAndWin()
    {
        if (Environment.GetEnvironmentVariable("FORGELINE_AIR_SERIES") is not { Length: > 0 } range) { Assert.Skip("Set FORGELINE_AIR_SERIES to the seeds, for example 1-20."); return; }
        string mode = Environment.GetEnvironmentVariable("FORGELINE_AIR_SERIES_MODE") ?? "both", output = Environment.GetEnvironmentVariable("FORGELINE_AIR_SERIES_OUTPUT")!;
        int[] ends = [.. range.Split('-').Select(int.Parse)];
        for (int seed = ends[0]; seed <= ends[^1]; seed++)
        {
            string line = Play((ulong)seed, mode, seed % 2 == 0);
            File.AppendAllText(output, line + Environment.NewLine);
        }
    }

    private const ulong MaximumTicks = 80_000;

    private static string Play(ulong seed, string mode, bool swap)
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, seed);
        // With the usual stores the first aircraft would need more than two hours.
        double stock = double.Parse(Environment.GetEnvironmentVariable("FORGELINE_AIR_SERIES_STOCK") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
        settings = settings with { Scenario = settings.Scenario with { StartingStock = new(1_200 * stock, 6_000, 800 * stock, 3_000 * stock, 18_000, 1_500 * stock, 1_500 * stock) } };
        settings = settings with { Scenario = OpponentDifficultyProfiles.Apply(settings.Scenario, new Dictionary<ulong, OpponentDifficultyId> { [1] = OpponentDifficultyId.Hard, [2] = OpponentDifficultyId.Hard }) };
        var configurations = new Dictionary<ulong, SkirmishOpponentConfiguration>(settings.Scenario.OpponentConfigurations);
        ulong with = swap ? 2UL : 1UL, without = 3 - with;
        // The seed alone hardly changes a match between two equal opponents. The commanders do.
        foreach (ulong player in new[] { 1UL, 2UL }) configurations[player] = OpponentCommanders.Lead(configurations[player], (OpponentCommanderId)(1 + (player == 1 ? seed / 2 : seed / 2 / 4 + seed / 2) % 4));
        foreach (ulong player in mode == "none" ? [1UL, 2UL] : mode == "one" ? [without] : Array.Empty<ulong>())
            configurations[player] = configurations[player] with { Tools = configurations[player].Tools & ~Air };
        settings = settings with { Scenario = settings.Scenario with { OpponentConfigurations = configurations } };
        using MatchRuntime match = MatchRuntime.Create(settings, TestContext.Current.CancellationToken);
        EntityRegistry entities = match.Simulation.Entities;
        if (Environment.GetEnvironmentVariable("FORGELINE_AIR_SERIES_RESEARCH") == "done")
            foreach (TechnologyDefinition technology in match.Services.TechnologyDefinitions.Definitions)
                foreach (PlayerId player in new PlayerId[] { new(1), new(2) })
                {
                    entities.AddComponent(entities.CreateEntity(), new CompletedTechnology(player, technology.Id, SimulationTick.Zero));
                    foreach (TechnologyCapabilityId capability in technology.Unlocks) entities.AddComponent(entities.CreateEntity(), new TechnologyCapabilityUnlock(player, capability, technology.Id, SimulationTick.Zero));
                }
        var idle = new Dictionary<EntityId, ulong>();
        var built = new SortedDictionary<string, HashSet<EntityId>>();
        ulong longest = 0;
        var time = Stopwatch.StartNew();
        while (!match.GetMatchState().IsTerminal && match.Simulation.CurrentTick.Value < MaximumTicks)
        {
            match.Simulation.RunTicks(100, TestContext.Current.CancellationToken);
            if (match.Simulation.CurrentTick.Value % 5_000 == 0 && Environment.GetEnvironmentVariable("FORGELINE_AIR_SERIES_PROGRESS") is { } progress) File.AppendAllText(progress, Report() + Moving() + Environment.NewLine);
            foreach (EntityId unit in entities.Query<UnitIdentity, ControllableEntity>())
            {
                bool drones = entities.HasComponent<StrikeLauncher>(unit), helicopter = entities.TryGetComponent(unit, out Helicopter pad), plane = entities.TryGetComponent(unit, out Aircraft stand);
                if (!drones && !helicopter && !plane) continue;
                string name = $"{entities.GetComponent<ControllableEntity>(unit).Owner.Value}:{match.Services.UnitDefinitions[entities.GetComponent<UnitIdentity>(unit).UnitId].DisplayName}";
                if (!built.TryGetValue(name, out HashSet<EntityId>? known)) built[name] = known = [];
                known.Add(unit);
                bool waits = helicopter && pad.Step is HelicopterStep.Ready or HelicopterStep.Parked && !pad.WantsService || plane && stand.Step == AircraftStep.Ready && !entities.HasComponent<FlightMember>(unit);
                // Only full tanks and weapons count: what waits for fuel or ammunition does not stand around for nothing.
                waits &= (!entities.TryGetComponent(unit, out UnitCombatReadiness readiness) || readiness.Fuel >= .9) && !(entities.TryGetComponent(unit, out Gunship gunship) && gunship.IsSpent);
                if (!waits) { idle.Remove(unit); continue; }
                idle.TryAdd(unit, match.Simulation.CurrentTick.Value);
                longest = Math.Max(longest, match.Simulation.CurrentTick.Value - idle[unit]);
            }
        }

        return Report();

        string Moving()
        {
            var states = new SortedDictionary<string, int>();
            foreach (EntityId unit in entities.Query<UnitIdentity, GroundMovementState>())
            {
                string key = $"{entities.GetComponent<GroundMovementState>(unit).Status}/{(entities.HasComponent<MovementOrder>(unit) ? "order" : "-")}/{(entities.HasComponent<NavigationPendingPath>(unit) ? "pending" : "-")}/{(entities.TryGetComponent(unit, out NavigationRouteState route) ? route.HasActiveWaypoint ? "route" : "idleroute" : "-")}/{(entities.HasComponent<NavigationFailureState>(unit) ? "failed" : "-")}";
                states[key] = states.GetValueOrDefault(key) + 1;
            }
            return $"\nMOVE {match.Simulation.CurrentTick} {string.Join(", ", states)} {match.Services.Navigation.LastDiagnostics}";
        }

        string Research(ulong player)
        {
            var units = new SortedDictionary<string, int>();
            foreach (EntityId unit in entities.Query<UnitIdentity, ControllableEntity>())
                if (entities.GetComponent<ControllableEntity>(unit).Owner.Value == player)
                {
                    UnitId kind = entities.GetComponent<UnitIdentity>(unit).UnitId;
                    string name = match.Services.UnitDefinitions[kind].DisplayName;
                    units[name] = units.GetValueOrDefault(name) + 1;
                }
            var known = new List<int>();
            foreach (EntityId item in entities.Query<CompletedTechnology>()) if (entities.GetComponent<CompletedTechnology>(item) is var done && done.Player.Value == player) known.Add((int)done.TechnologyId.Value);
            var buildings = new List<int>();
            foreach (EntityId item in entities.Query<CompletedBuilding>()) if (entities.GetComponent<CompletedBuilding>(item) is var done && done.Owner.Value == player) buildings.Add((int)done.BuildingId.Value);
            return $"P{player} {string.Join(',', units.Select(static pair => $"{pair.Key} {pair.Value}"))} research {Planned(player)} technologies {string.Join(',', known)} buildings {string.Join(',', buildings.Distinct().Order())} bases {string.Join(' ', Bases(player))} ";
        }

        IEnumerable<string> Bases(ulong player)
        {
            foreach (EntityId item in (EntityId[])[.. entities.Query<UnitProductionFacility>(QueryIterationOrder.StableByEntityIndex)])
            {
                UnitProductionFacility facility = entities.GetComponent<UnitProductionFacility>(item);
                if (facility.Owner.Value != player) continue;
                string stock = string.Join('/', new[] { ResourceIds.Steel, ResourceIds.Electronics, ResourceIds.Fuel, ResourceIds.Ammunition }.Select(resource => match.Inventories.GetQuantity(facility.InputInventory, resource).ToString("F0", System.Globalization.CultureInfo.InvariantCulture)));
                yield return $"{entities.GetComponent<CompletedBuilding>(item).BuildingId.Value}={facility.Status}:{facility.ActiveUnit.Value}:{stock}:{(entities.TryGetComponent(item, out PowerConsumer power) ? power.State : default)}";
            }
            string Stock(InventoryId inventory) => string.Join('/', new[] { ResourceIds.Steel, ResourceIds.Electronics, ResourceIds.Fuel, ResourceIds.Ammunition }.Select(resource => match.Inventories.GetQuantity(inventory, resource).ToString("F0", System.Globalization.CultureInfo.InvariantCulture)));
            foreach (EntityId item in (EntityId[])[.. entities.Query<StorageDepot>(QueryIterationOrder.StableByEntityIndex)])
                if (entities.GetComponent<StorageDepot>(item) is var depot && depot.Owner.Value == player)
                    yield return $"depot={Stock(depot.InventoryId)}";
            foreach (EntityId item in (EntityId[])[.. entities.Query<CargoTransport, CargoTransportRuntimeState>(QueryIterationOrder.StableByEntityIndex)])
                if (entities.GetComponent<CargoTransport>(item).Owner.Value == player && entities.GetComponent<CargoTransportRuntimeState>(item) is var old && old.Lifecycle != CargoTransportLifecycleState.Idle && old.StateChangedAtTick.Value + 4_000 < match.Simulation.CurrentTick.Value)
                {
                    EntityId building = entities.TryGetComponent(item, out VehicleDockVisit visit) ? visit.Building : entities.TryGetComponent(item, out VehicleQueueEntry entry) ? entry.Building : default;
                    var box = visit.Pose.CorridorBounds;
                    Vector3 low = box.Minimum - new Vector3(4), high = box.Maximum + new Vector3(4);
                    string near = string.Join('+', ((EntityId[])[.. entities.Query<WorldTransform, SpatialPresence>()]).Where(other => other != item && entities.GetComponent<SpatialPresence>(other).CreateEntry(other, entities.GetComponent<WorldTransform>(other)).Bounds is var b && b.Minimum.X < high.X && b.Maximum.X > low.X && b.Minimum.Z < high.Z && b.Maximum.Z > low.Z)
                        .Select(other => $"{other}:{(entities.TryGetComponent(other, out UnitIdentity unit) ? match.Services.UnitDefinitions[unit.UnitId].DisplayName : entities.TryGetComponent(other, out CompletedBuilding house) ? "building " + house.BuildingId.Value : "other")}{entities.GetComponent<WorldTransform>(other).Position:F0}"));
                    yield return $"\nSTUCK {item} at {entities.GetComponent<WorldTransform>(item).Position:F0} for {(building.IsValid && entities.IsAlive(building) ? entities.GetComponent<CompletedBuilding>(building).BuildingId.Value : 0)} {building} visit {visit.Status}/{visit.Reason} start {visit.Pose.ApproachStart:F0} entry {visit.Pose.Entry:F0} exit {visit.Pose.Exit:F0} queue {(entities.TryGetComponent(item, out VehicleQueueEntry wait) ? $"{wait.Position}/{wait.WaitReason}" : "-")} holding {(entities.TryGetComponent(item, out VehicleQueueHolding hold) ? hold : "-")} order {(entities.TryGetComponent(item, out MovementOrder go) ? go.WorldTarget : "-")} slot {(building.IsValid && entities.IsAlive(building) && entities.TryGetComponent(building, out VehicleDockSlot slot) ? slot.Truck : "-")} NEAR {near}\n";
                }

            if (entities.IsAlive(match.GetBase(new(player)).CommandCore) && entities.TryGetComponent(match.GetBase(new(player)).CommandCore, out InventoryStorage core) && match.Inventories.Contains(core.InventoryId)) yield return $"core={Stock(core.InventoryId)}";
            foreach (EntityId item in (EntityId[])[.. entities.Query<CargoTransport>(QueryIterationOrder.StableByEntityIndex)])
                if (entities.GetComponent<CargoTransport>(item) is var truck && truck.Owner.Value == player)
                    yield return entities.TryGetComponent(item, out CargoTransportOrder order) && entities.TryGetComponent(item, out CargoTransportRuntimeState state)
                        ? $"truck={state.Lifecycle}:{order.ResourceId.Value}x{order.RequestedQuantity:F0}>{order.Destination}/{state.WaitReason}/{state.FailureReason}/{state.StateChangedAtTick}/fuel {(entities.TryGetComponent(item, out UnitFuelState tank) ? match.Inventories.GetQuantity(tank.InventoryId, ResourceIds.Fuel) : -1):F0}/{entities.GetComponent<WorldTransform>(item).Position:F0}" : "truck=idle";
        }

        string Planned(ulong player)
        {
            foreach (EntityId item in entities.Query<SkirmishOpponentController>())
                if (entities.GetComponent<SkirmishOpponentController>(item).Player.Value == player && match.Opponents.CaptureResearch(item) is var plan) return $"{plan.Technology.Value}:{plan.Reason}:{plan.Block}:{entities.GetComponent<SkirmishOpponentState>(item).StrategicState}";
            return "";
        }

        string Report()
        {
            MatchState state = match.GetMatchState();
            return $"{seed} mode={mode} air={(mode == "one" ? with : 0)} winner={state.Winner.Value} tick={match.Simulation.CurrentTick.Value} s={time.Elapsed.TotalSeconds:F0} idle={longest} " +
                string.Join(' ', built.Select(static pair => $"[{pair.Key} {pair.Value.Count}]")) + " | " +
                string.Join(' ', match.Opponents.CaptureToolUses().Where(static use => (use.Tool & Air) != 0).Select(static use => $"{use.Player}:{use.Tool}={use.Uses}({use.Reason})")) + " | " + Research(1) + Research(2);
        }
    }
}
