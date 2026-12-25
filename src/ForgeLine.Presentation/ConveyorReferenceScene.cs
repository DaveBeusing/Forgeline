using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Conveyors built, run and driven under in a real match on Central Divide. Placement, states, belt movement
/// and vehicle positions come from the simulation. Only the depot stock and the damage are prepared.
/// </summary>
internal static class ConveyorReferenceScene
{
    private const float PortHeight = 5.8f;
    private static readonly PlayerId Player = new(1);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    // The flattest open ground of the western build area.
    internal static readonly Vector3 Yard = new(420, 0, 1724);
    
    // The start road leaves the western base along this line.
    internal static readonly Vector3 TrafficTarget = new(600, 0, 1536);

    internal static readonly ConveyorModule[] GalleryModules =
    [
        ConveyorModule.ShortSegment, ConveyorModule.Standard, ConveyorModule.CurveLeft, ConveyorModule.CurveRight,
        ConveyorModule.RampUp, ConveyorModule.RampDown, ConveyorModule.Merger, ConveyorModule.Splitter,
        ConveyorModule.InputAdapter, ConveyorModule.OutputAdapter, ConveyorModule.Support, ConveyorModule.RaisedSupport
    ];

    internal sealed record Drive(PresentationSnapshot Snapshot, EntityId Vehicle, WorldTransform[] Trace,
        ConveyorOwnedPiece[] Pieces);

    internal static bool Contains(VisualReferenceSceneKind kind) =>
        kind is >= VisualReferenceSceneKind.ConveyorModules and <= VisualReferenceSceneKind.ConveyorTrafficTank;

    internal static VisualReferenceScene Create(VisualReferenceSceneKind kind, RuntimeAssetCatalog? assets)
    {
        if (kind >= VisualReferenceSceneKind.ConveyorTrafficCargoTruck)
        {
            Drive drive = DriveUnder(kind switch
            {
                VisualReferenceSceneKind.ConveyorTrafficCargoTruck => UnitIds.CargoTruck,
                VisualReferenceSceneKind.ConveyorTrafficSupplyTruck => UnitIds.SupplyTruck,
                _ => UnitIds.MainBattleTank
            }, assets);
            return Scene(kind, TrafficTarget, drive.Snapshot, drive.Trace);
        }

        using var yard = new Session(assets);
        if (kind == VisualReferenceSceneKind.ConveyorModules) BuildGallery(yard);
        else BuildStates(yard, powered: kind == VisualReferenceSceneKind.ConveyorStates);
        return Scene(kind, Yard, yard.Capture(), Array.Empty<WorldTransform>());
    }

    /// <summary>Every buildable module once, plus an end cap and a raised crossing over a running lane.</summary>
    private static void BuildGallery(Session yard)
    {
        yard.Build(BuildingIds.PowerPlant, Yard - Vector3.UnitX * 56);
        for (int i = 0; i < GalleryModules.Length; i++)
        {
            ConveyorModule module = GalleryModules[i];
            yard.Place(module, Yard + new Vector3((i % 4 - 1.5f) * 16, 0, (i / 4) * 16 - 24),
                tier: module == ConveyorModule.RaisedSupport ? 1 : 0);
        }
        Vector3 crossing = Yard + new Vector3(8, 0, 24);
        yard.Place(ConveyorModule.Standard, crossing, BuildingOrientation.East);
        yard.Place(ConveyorModule.Overpass, crossing);
        Vector3 end = Yard + new Vector3(-24, 0, 24);
        yard.Place(ConveyorModule.Standard, end);
        yard.Place(ConveyorModule.Endcap, end + Vector3.UnitZ * 4.4f);
        yard.Run(10);
    }

    /// <summary>
    /// A running belt between two depots, a belt held up by a full depot, an empty feeder, a chain without a
    /// destination, a lone piece, and a chain with damaged, critical, destroyed and repaired pieces.
    /// </summary>
    internal static void BuildStates(Session yard, bool powered)
    {
        if (powered) yard.Build(BuildingIds.PowerPlant, Yard - Vector3.UnitX * 56);
        (_, EntityId destination) = BuildLine(yard, Yard, BuildingOrientation.North, reach: 23, free: double.MaxValue);
        BuildLine(yard, Yard + Vector3.UnitZ * 24, BuildingOrientation.North, reach: 23, free: 12);

        Vector3 feeder = yard.Port(destination, "west.secondary", input: true).Position - Vector3.UnitY * PortHeight;
        yard.Execute(new(ConveyorEdit.Build, ConveyorModule.Route, feeder - Vector3.UnitX * 12, feeder,
            BuildingOrientation.North, 0, true, DestinationPortBuilding: destination));

        yard.Place(ConveyorModule.Standard, Yard + new Vector3(-24, 0, -20), BuildingOrientation.East);
        for (int i = 0; i < 3; i++)
            yard.Place(ConveyorModule.Standard, Yard + new Vector3(i * 8, 0, -20), BuildingOrientation.East);

        var worn = new EntityId[4];
        for (int i = 0; i < worn.Length; i++)
            worn[i] = yard.Place(ConveyorModule.Standard, Yard + new Vector3(i * 8 - 12, 0, -32), BuildingOrientation.East);
        yard.SetHealth(worn[0], .5);
        yard.SetHealth(worn[1], .15);
        yard.SetHealth(worn[2], 0);
        yard.SetHealth(worn[3], 0);
        yard.Run(1);
        yard.Repair(worn[3]);
        yard.Run(200);
    }

    /// <summary>
    /// Sends one vehicle along the road that the belt spans.
    /// </summary>
    internal static Drive DriveUnder(UnitId unit, RuntimeAssetCatalog? assets) =>
        DriveUnder(unit, assets, -Vector3.UnitX * 40, Vector3.UnitX * 40);

    /// <summary>Drives between two points, given from the middle of the belt.</summary>
    internal static Drive DriveUnder(UnitId unit, RuntimeAssetCatalog? assets, Vector3 start, Vector3 end)
    {
        using var yard = new Session(assets);
        yard.Build(BuildingIds.PowerPlant, Yard - Vector3.UnitX * 56);
        BuildLine(yard, TrafficTarget, BuildingOrientation.East, reach: 27, free: double.MaxValue);
        yard.Run(100);

        MatchRuntime match = yard.Match;
        UnitDefinition definition = match.Services.UnitDefinitions[unit];
        EntityId vehicle = match.UnitFactory.Create(definition,
            yard.Ground(TrafficTarget + start) + Vector3.UnitY * definition.Movement.HeightOffset, Player);
        yard.Run(2);
        yard.Submit(new MoveEntitiesCommand(Player, [vehicle], yard.Ground(TrafficTarget + end),
            match.Simulation.CurrentTick));

        var trace = new List<WorldTransform>();
        PresentationSnapshot? under = null;
        float closest = float.MaxValue;
        for (int tick = 0; tick < 800; tick++)
        {
            WorldTransform current = match.Simulation.Entities.GetComponent<WorldTransform>(vehicle);
            trace.Add(current);
            float distance = MathF.Abs(current.Position.X - TrafficTarget.X);
            if (distance < closest)
            {
                closest = distance;
                under = yard.Capture();
            }
            Vector3 remaining = current.Position - TrafficTarget - end;
            if (new Vector2(remaining.X, remaining.Z).Length() < 4) break;
            yard.Run(1);
        }
        return new(under ?? throw new InvalidOperationException("The vehicle was never observed."), vehicle,
            trace.ToArray(), yard.Pieces().ToArray());
    }

    /// <summary>Two depots and the belt between them; the second one still has room for <paramref name="free"/>.</summary>
    private static (EntityId Source, EntityId Destination) BuildLine(Session yard, Vector3 center,
        BuildingOrientation orientation, float reach, double free)
    {
        Vector3 half = Vector3.Transform(Vector3.UnitX * reach, BuildingFootprint.GetRotation(orientation));
        EntityId source = yard.Build(BuildingIds.StorageDepot, center - half, orientation);
        EntityId destination = yard.Build(BuildingIds.StorageDepot, center + half, orientation);
        yard.Fill(source, ResourceIds.Steel, leave: 0);
        if (free < double.MaxValue) yard.Fill(destination, ResourceIds.Steel, leave: free);
        yard.Connect(source, "east.primary", destination, "west.primary");
        return (source, destination);
    }

    private static VisualReferenceScene Scene(VisualReferenceSceneKind kind, Vector3 target,
        PresentationSnapshot snapshot, WorldTransform[] trace)
    {
        var terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        if (!terrain.TrySampleHeight(target.X, target.Z, out float height))
            throw new InvalidOperationException("Conveyor yard lies outside terrain.");
        target.Y = height;
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { kind, version = 1, target, instances = snapshot.Instances.ToArray(), trace }, JsonOptions)));
        return new(kind, target, snapshot, default, fingerprint);
    }

    /// <summary>One match without computer players, driven through its normal commands.</summary>
    internal sealed class Session : IDisposable
    {
        private readonly PresentationSnapshotBuffer _snapshots = new();

        internal Session(RuntimeAssetCatalog? assets)
        {
            MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(
                MatchScenarioProfile.Gameplay, VisualReferenceScene.Seed);
            Match = MatchRuntime.Create(settings with
            {
                Participants = CentralDivideScenario.CreateDefaultParticipants(false, false),
                Scenario = settings.Scenario with
                {
                    StartingStock = SkirmishStartingStock.Standard with { Steel = 3_000 }
                }
            });
            var gateway = new PlayerCommandGateway(Match.Simulation, Match.Services.BuildingCommands,
                Match.BattlefieldRuntime.MatchStateEntity);
            Match.Simulation.RegisterTickObserver(new PresentationExtractor(_snapshots,
                new PresentationExtractionContext(Match, Player, new PresentationInteractionState(), gateway),
                runtimeAssets: assets));
        }

        internal MatchRuntime Match { get; }

        internal void Run(ulong ticks) => Match.Simulation.RunTicks(ticks);

        internal PresentationSnapshot Capture() => _snapshots.TryReadLatest(out PresentationSnapshot? snapshot)
            ? snapshot : throw new InvalidOperationException("The conveyor yard published no snapshot.");

        internal IReadOnlyList<ConveyorOwnedPiece> Pieces() =>
            ConveyorConstructionService.Capture(Match.Simulation.Entities, Player, Match.Inventories);

        internal Vector3 Ground(Vector3 point) => Match.Terrain.TrySampleHeight(point.X, point.Z, out float height)
            ? point with { Y = height } : throw new InvalidOperationException("Conveyor yard lies outside terrain.");

        internal void Submit(ISimulationCommand command)
        {
            Match.Simulation.SubmitCommand(command, Match.Simulation.CurrentTick.Next(),
                new SimulationCommandSource(Player.Value));
            Match.Simulation.AdvanceOneTick();
        }

        internal EntityId Build(BuildingId building, Vector3 position,
            BuildingOrientation orientation = BuildingOrientation.North)
        {
            Submit(new BuildCommand(Player, building, position, orientation,
                Match.GetBase(Player).CommandCore, Match.Simulation.CurrentTick));
            if (!Match.Services.BuildingCommands.TryGetLastResult(Player, out BuildCommandResult result) || !result.Accepted)
                throw new InvalidOperationException($"{building} was rejected: {result.RejectionReason}, {result.PlacementFailure}.");
            if (!Match.RunUntil(match => match.Simulation.Entities.HasComponent<CompletedBuilding>(result.CreatedSite), 1_000))
                throw new InvalidOperationException($"{building} was not completed.");
            return result.CreatedSite;
        }

        internal void Execute(ConveyorBuildRequest request)
        {
            var command = new ConveyorConstructionCommand(Match.Services.Conveyors, Player, request,
                Match.GetBase(Player).CommandCore, Match.Simulation.CurrentTick);
            Submit(command);
            if (!command.Accepted)
                throw new InvalidOperationException($"{request.Edit} {request.Module} was rejected: {command.Result}.");
        }

        internal EntityId Place(ConveyorModule module, Vector3 position,
            BuildingOrientation orientation = BuildingOrientation.North, int tier = 0)
        {
            var before = Pieces().Select(piece => piece.Entity).ToHashSet();
            position = Ground(position);
            Execute(new(ConveyorEdit.Build, module, position, position, orientation, tier, true));
            return Pieces().First(piece => !before.Contains(piece.Entity) &&
                (piece.Piece.Placement.Module == module || module == ConveyorModule.Overpass)).Entity;
        }

        internal ConveyorBuildingPort Port(EntityId building, string key, bool input) =>
            ConveyorConstructionService.CapturePorts(Match.Simulation.Entities, Player)
                .Single(port => port.Building == building && port.Key == key && port.Input == input);

        internal void Connect(EntityId source, string output, EntityId destination, string input) =>
            Execute(new(ConveyorEdit.Build, ConveyorModule.Route,
                Port(source, output, false).Position - Vector3.UnitY * PortHeight,
                Port(destination, input, true).Position - Vector3.UnitY * PortHeight,
                BuildingOrientation.North, 0, true, SourcePortBuilding: source, DestinationPortBuilding: destination,
                AutomaticRouting: true, AutomaticHeight: true));

        /// <summary>Fills a building's store with one material until only <paramref name="leave"/> still fits.</summary>
        internal void Fill(EntityId building, ResourceId resource, double leave)
        {
            InventoryId inventory = Match.Simulation.Entities.GetComponent<InventoryStorage>(building).InventoryId;
            double room = Match.Inventories.GetAddableQuantity(inventory, resource, Match.Inventories.GetRemainingCapacity(inventory));
            if (!Match.Inventories.Add(inventory, resource, room - leave).Succeeded)
                throw new InvalidOperationException("The depot cannot hold the prepared stock.");
        }

        internal void SetHealth(EntityId piece, double fraction)
        {
            double maximum = Match.Simulation.Entities.GetComponent<HealthState>(piece).Maximum;
            Match.Simulation.Entities.SetComponent(piece, new HealthState(maximum * fraction, maximum));
        }

        internal void Repair(EntityId piece)
        {
            ConveyorPlacement placement = Pieces().Single(row => row.Entity == piece).Piece.Placement;
            Execute(new(ConveyorEdit.Repair, placement.Module, placement.Pivot, placement.Pivot,
                placement.Orientation, placement.Tier, true, Target: piece));
        }

        public void Dispose() => Match.Dispose();
    }
}
