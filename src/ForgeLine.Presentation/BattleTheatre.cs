using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>Size of the large battle. Everything grows with the area of the map, so the density stays the same.</summary>
/// <param name="Scale">Map side in steps of 4,096 m.</param>
/// <param name="UnitsPerSide">Size of each army, or null for full strength. The industry stays the same.</param>
/// <param name="AirUnitsPerSide">Aircraft, helicopters and drones of each side. With them, a part of each army on the ground is air defence and drone teams.</param>
public readonly record struct BattleTheatrePlan(int Scale, int? UnitsPerSide = null, int AirUnitsPerSide = 0)
{
    internal const int SquadsPerFront = 120, VehiclesPerFront = 80, EffectsPerFront = 60, PartsPerFront = 300;

    public int MapSizeInChunks => 16 * Scale;
    public int Fronts => 5 * Scale * Scale;
    public int Squads => Fronts * SquadsPerFront;
    public int Vehicles => Fronts * VehiclesPerFront;
    public int Effects => Fronts * EffectsPerFront;
    /// <summary>Buildings and conveyor parts together.</summary>
    public int IndustryParts => Fronts * PartsPerFront;

    /// <summary>Units that stand on one front for one side.</summary>
    private int UnitsPerFrontAndSide => UnitsPerSide is { } units ? units / Fronts : (SquadsPerFront + VehiclesPerFront) / 2;

    internal BattleReferenceScene.Plan Armies
    {
        get
        {
            int squads = UnitsPerFrontAndSide * SquadsPerFront / (SquadsPerFront + VehiclesPerFront);
            return Front with { Squads = squads * 2, Vehicles = (UnitsPerFrontAndSide - squads) * 2 };
        }
    }

    internal static BattleReferenceScene.Plan Front => new(SquadsPerFront, VehiclesPerFront, EffectsPerFront, 8, 0, 60, 105, 85);
}

/// <summary>
/// Two armies on a whole map with industry behind every front. It is either frozen into a reference picture or runs
/// on as a live battle, so pictures and simulation are measured with the same load.
/// </summary>
public sealed class BattleTheatre : IDisposable
{
    private const int Version = 2, MaximumWaitTicks = 40, MaximumMoves = 6;
    private const float MinimumStartDistanceMeters = 500, EdgeMeters = 500, IndustryDistanceMeters = 270;
    private static readonly PlayerId Player = new(1), Opponent = new(2);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    private static readonly BuildingId[] Buildings =
    [
        BuildingIds.StorageDepot, BuildingIds.Smelter, BuildingIds.PowerPlant, BuildingIds.Refinery, BuildingIds.SupplyDepot,
        BuildingIds.ElectronicsPlant, BuildingIds.VehicleFactory, BuildingIds.AmmunitionPlant, BuildingIds.LogisticsHub, BuildingIds.Barracks
    ];

    // What flies over one front, in this order, and what fires back from the ground.
    private static readonly UnitId[] Wing = [UnitIds.Gunship, UnitIds.Fighter, UnitIds.Gunship, UnitIds.GroundAttackAircraft, UnitIds.ReconDrone, UnitIds.TransportHelicopter, UnitIds.Gunship, UnitIds.Fighter];
    private static readonly UnitId[] AirDefenceVehicles = [UnitIds.FlakTank, UnitIds.AirDefenceLauncher, UnitIds.FlakTank, UnitIds.JammingVehicle];
    private static readonly UnitId[] AirDefenceSquads = [UnitIds.AirDefenceTeam, UnitIds.DroneTeam, UnitIds.AirDefenceTeam];
    private const float FlyingStartMeters = 260;

    private readonly BattleTheatrePlan _plan;
    private readonly MatchComposition _composition;
    private readonly PlayerCommandGateway _gateway;
    private readonly TimedExtractor _extractor;
    private readonly Front[] _fronts;

    public BattleTheatre(BattleTheatrePlan plan, MatchComposition composition, IChunkDecorationProvider decorations,
        TerrainPresentationProfile profile, RuntimeAssetCatalog? assets, bool background = false,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(composition);
        _plan = plan;
        _composition = composition;
        Match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(
            MatchScenarioProfile.Gameplay, VisualReferenceScene.Seed, composition: composition) with
        {
            Participants = CentralDivideScenario.CreateDefaultParticipants(false, false),
            // With pictures beside the ticks everything runs as in a match, and that has workers.
            SchedulerOwnership = background ? MatchSchedulerOwnership.Runtime : MatchSchedulerOwnership.None
        }, token);
        try
        {
            Map = new(profile.Water?.Ground ?? Match.Terrain, profile, Match.Battlefield);
            _gateway = new(Match.Simulation, Match.Services.BuildingCommands, Match.BattlefieldRuntime.MatchStateEntity);
            var direct = new PresentationExtractor(Snapshots,
                new PresentationExtractionContext(Match, Player, new PresentationInteractionState(), _gateway), assets, decorations);
            Background = background ? new(direct) : null;
            _extractor = new(Background is null ? direct : Background);
            Match.Simulation.RegisterTickObserver(_extractor);
            ChunkDecorationSnapshot scenery = decorations.Capture();
            _fronts = [.. SelectFronts(Match.Battlefield, plan.Fronts).Select((target, index) => new Front(Match, target, (uint)index + 1, scenery))];
            foreach (Front front in _fronts)
            {
                BuildIndustry(front);
                Deploy(front);
            }
        }
        catch
        {
            Background?.Dispose();
            Match.Dispose();
            throw;
        }
    }

    public ReferenceMap Map { get; }

    public PresentationSnapshotBuffer Snapshots { get; } = new();

    /// <summary>Middle of every front, in the order in which the camera visits them.</summary>
    public IReadOnlyList<Vector3> Fronts => [.. _fronts.Select(front => front.Ground.Target)];

    /// <summary>Prepares the snapshots beside the ticks. Null when every tick waits for its snapshot.</summary>
    public BackgroundPresentationExtractor? Background { get; }

    /// <summary>The part of the last tick that belonged to the snapshot.</summary>
    public TimeSpan LastExtraction => _extractor.Last;

    public ulong CurrentTick => Match.Simulation.CurrentTick.Value;

    public double TicksPerSecond => Match.Simulation.Clock.TicksPerSecond;

    internal MatchRuntime Match { get; }

    /// <summary>Both sides advance on every front and fire at will.</summary>
    public void StartFighting()
    {
        EntityRegistry entities = Match.Simulation.Entities;
        foreach (Front front in _fronts)
            foreach (bool own in new[] { true, false })
                Attack(front, own, [.. front.Units.Where(unit => unit.Own == own && entities.IsAlive(unit.Entity)).Select(unit => unit.Entity)]);
    }

    /// <summary>
    /// Only one front fights, as in a long match, where the armies meet now here and now there. All others hold their fire,
    /// and a new unit replaces each one that has fallen there, at the place where that one started.
    /// </summary>
    /// <returns>The number of new units.</returns>
    public int FightOnly(int index)
    {
        EntityRegistry entities = Match.Simulation.Entities;
        int sent = 0;
        foreach (Front front in _fronts)
        {
            Deployed[] fallen = [.. front.Units.Where(unit => !entities.IsAlive(unit.Entity))];
            front.Units.RemoveAll(fallen.Contains);
            foreach (Deployed unit in front.Units) entities.SetComponent(unit.Entity, new FirePolicyState(FirePolicy.HoldFire));
            foreach (Deployed unit in fallen) Deploy(front, unit.Id, unit.Own, unit.Position);
            sent += fallen.Length;
        }
        Front active = _fronts[index % _fronts.Length];
        foreach (bool own in new[] { true, false })
            Attack(active, own, [.. active.Units.Where(unit => unit.Own == own).Select(unit => unit.Entity)]);
        return sent;
    }

    private void Attack(Front front, bool own, EntityId[] units)
    {
        foreach (EntityId unit in units) Match.Simulation.Entities.SetComponent(unit, new FirePolicyState(FirePolicy.FireAtWill));
        PlayerId side = own ? Player : Opponent;
        if (_plan.AirUnitsPerSide > 0)
        {
            SendJets(front, side, units);
            units = [.. units.Where(unit => !IsJet(unit))];
        }
        Match.Simulation.SubmitCommand(PlayerTacticalActionCommand.AttackMove(side, units,
            front.Ground.Target + BattleGround.Forward(own) * 60, Match.Simulation.CurrentTick, FormationTemplate.Line,
            Match.Intelligence, Match.Services.Weapons, Match.Services.ArtilleryWeapons),
            Match.Simulation.CurrentTick.Next(), new SimulationCommandSource(side.Value));
    }

    private bool IsJet(EntityId unit) => Match.Simulation.Entities.HasComponent<Aircraft>(unit);

    // Fighters guard the front, and the others attack what stands there. They come from outside, as their airfields would not fit on the map.
    private void SendJets(Front front, PlayerId side, EntityId[] units)
    {
        foreach (IGrouping<FlightOrderKind, EntityId> flight in units.Where(IsJet).GroupBy(unit =>
            Match.Simulation.Entities.GetComponent<UnitIdentity>(unit).UnitId == UnitIds.Fighter ? FlightOrderKind.Patrol : FlightOrderKind.Strike))
            Match.Simulation.SubmitCommand(new MoveEntitiesCommand(side, [.. flight], front.Ground.Target, Match.Simulation.CurrentTick, shape: new MoveShape { Flight = flight.Key }),
                Match.Simulation.CurrentTick.Next(), new SimulationCommandSource(side.Value));
    }

    /// <summary>Advances the match by one tick.</summary>
    /// <returns>The time of the tick without the extraction, which <see cref="LastExtraction"/> holds.</returns>
    public TimeSpan Advance()
    {
        long start = Stopwatch.GetTimestamp();
        Match.Simulation.AdvanceOneTick();
        return Stopwatch.GetElapsedTime(start) - _extractor.Last;
    }

    public int CountUnits() => _fronts.Sum(front => front.Units.Count(unit => Match.Simulation.Entities.IsAlive(unit.Entity)));

    /// <summary>The battle as one picture. Shots and explosions are placed effects, as in the smaller battles.</summary>
    public VisualReferenceScene Freeze()
    {
        // Sensors check only a few targets per tick. Nobody moves, so an opponent stays where it was last seen.
        var seen = new Dictionary<EntityId, RenderInstance>();
        PresentationSnapshot snapshot = Observe(20);
        for (int round = 0; ; round++)
        {
            for (int wait = 0; wait < MaximumWaitTicks && !SeesEverybody(); wait++) snapshot = Observe(1);
            if (SeesEverybody() || round == MaximumMoves) break;
            // A fold of the ground can hide an opponent for good. It gets another place.
            foreach (Front front in _fronts)
                foreach (EntityId hidden in front.Units.Where(unit => !seen.ContainsKey(unit.Entity)).Select(unit => unit.Entity).ToArray())
                {
                    UnitId id = Match.Simulation.Entities.GetComponent<UnitIdentity>(hidden).UnitId;
                    front.Units.RemoveAll(unit => unit.Entity == hidden);
                    Match.Simulation.Entities.DestroyEntity(hidden);
                    Deploy(front, id, own: false, 3.2f);
                }
        }

        List<RenderInstance> instances = [.. snapshot.Instances.ToArray().Where(instance => !instance.VfxFeature.IsSpecified)];
        HashSet<EntityId> shown = [.. instances.Select(instance => instance.Entity)];
        instances.AddRange(_fronts.SelectMany(front => front.Units).Where(unit => !shown.Contains(unit.Entity) && seen.ContainsKey(unit.Entity))
            .Select(unit => seen[unit.Entity]));
        var marks = new GroundMarkField();
        for (int f = 0; f < _fronts.Length; f++)
        {
            Front front = _fronts[f];
            BattleReferenceScene.Plan plan = BattleTheatrePlan.Front;
            BattleReferenceScene.AddEffects(instances, plan, front.Ground, front.Wrecks, front.Vehicles, snapshot.Tick,
                0xC000_0000 + (uint)(f * plan.Effects));
            for (int i = 0; i < plan.Marks; i++)
            {
                Vector3 position = front.Ground.Scatter(i % 2 == 0, plan.Width, plan.Depth, 0);
                if (Match.Terrain.TrySampleNormal(position.X, position.Z, out Vector3 normal))
                    marks.Add(new(i % 3 == 0 ? GroundMarkKind.Scorch : GroundMarkKind.Crater, position, Vector3.Normalize(normal), 2.5f + i % 4, .9f));
            }
        }
        GroundMarkSnapshot groundMarks = marks.Capture();
        PresentationSnapshot battle = new(snapshot.Tick, snapshot.TickDuration, snapshot.SimulationEntityCount, instances.ToArray(),
            snapshot.Intelligence, snapshot.SessionId, snapshot.PlayerExperience, playerActions: snapshot.PlayerActions,
            vfxMetrics: snapshot.VfxMetrics, strategicOverlay: snapshot.StrategicOverlay)
        {
            ChunkDecorations = snapshot.ChunkDecorations, SettlementDamage = snapshot.SettlementDamage, SceneryBreaks = snapshot.SceneryBreaks,
            DecalMetrics = snapshot.DecalMetrics, GroundMarks = groundMarks
        };
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            kind = VisualReferenceSceneKind.BattleTheatre, version = Version, _composition.Key, _composition.Identity, _plan.Scale, Fronts, instances,
            marks = groundMarks.Chunks.Select(chunk => chunk.Marks.ToArray())
        }, JsonOptions)));
        return new(VisualReferenceSceneKind.BattleTheatre, _fronts[0].Ground.Target, battle, default, fingerprint)
        {
            Map = Map, CameraStops = Fronts,
            Overlay = new(new DebugDraw { Enabled = true }, default, StrategicOverlayMode.None)
        };

        bool SeesEverybody()
        {
            foreach (RenderInstance instance in snapshot.Instances.ToArray())
                if (instance.UnitFeature.IsSpecified) seen[instance.Entity] = instance;
            return _fronts.All(front => front.Units.All(unit => seen.ContainsKey(unit.Entity)));
        }
    }

    public void Dispose()
    {
        Background?.Dispose();
        Match.Dispose();
    }

    private PresentationSnapshot Observe(ulong ticks)
    {
        Match.Simulation.RunTicks(ticks);
        return Snapshots.TryReadLatest(out PresentationSnapshot? latest)
            ? latest : throw new InvalidOperationException("The battle published no snapshot.");
    }

    private void Deploy(Front front)
    {
        EntityRegistry entities = Match.Simulation.Entities;
        BattleReferenceScene.Plan plan = _plan.Armies;
        for (int i = 0; i < plan.Wrecks; i++)
        {
            UnitDefinition definition = Match.Services.UnitDefinitions[Family(i)];
            Vector3 position = front.Ground.Scatter(i % 2 != 0, plan.Width * .7f, plan.Depth * .4f, 6);
            front.Wrecks.Add(position);
            EntityId wreck = entities.CreateEntity();
            entities.AddComponent(wreck, new WorldTransform(position + Vector3.UnitY * definition.Movement.HeightOffset,
                front.Ground.Facing(i % 2 != 0, 1.2f), definition.VisualScale));
            entities.AddComponent(wreck, new VisualIdentity(definition.VisualId));
            entities.AddComponent(wreck, new UnitWreckPresentationIdentity(definition.Id, new(1)));
        }
        bool air = _plan.AirUnitsPerSide > 0;
        for (int i = 0; i < plan.Vehicles; i++) front.Vehicles.Add(Deploy(front, air && i / 2 < AirDefenceVehicles.Length ? AirDefenceVehicles[i / 2] : Family(i / 2), i % 2 == 0, 5));
        for (int i = 0; i < plan.Squads; i++) Deploy(front, air && i / 2 < AirDefenceSquads.Length ? AirDefenceSquads[i / 2] : i % 8 < 6 ? UnitIds.RifleSquad : UnitIds.CombatEngineer, i % 2 == 0, 3.2f);
        for (int i = 0; i < _plan.AirUnitsPerSide / _plan.Fronts * 2; i++) Launch(front, Wing[i / 2 % Wing.Length], i % 2 == 0, i / 2);

        static UnitId Family(int index) => BattleReferenceScene.Vehicles[index % BattleReferenceScene.Vehicles.Length];
    }

    private Vector3 Deploy(Front front, UnitId id, bool own, float clearance)
    {
        Vector3 position = front.Ground.Scatter(own, BattleTheatrePlan.Front.Width, BattleTheatrePlan.Front.Depth, clearance);
        Deploy(front, id, own, position);
        return position;
    }

    private void Launch(Front front, UnitId id, bool own, int index)
    {
        Vector3 forward = BattleGround.Forward(own), side = new(forward.Z, 0, -forward.X);
        Vector3 place = front.Ground.Target - forward * (FlyingStartMeters + index % 2 * 60) + side * ((index - 3.5f) * 45);
        place.Y = Match.Terrain.TrySampleHeight(place.X, place.Z, out float height) ? height : front.Ground.Target.Y;
        Deploy(front, id, own, place + Vector3.UnitY * FlyingHeight(id));
    }

    private static float FlyingHeight(UnitId id) => id == UnitIds.Fighter || id == UnitIds.GroundAttackAircraft ? 260 : 60;

    private EntityId Deploy(Front front, UnitId id, bool own, Vector3 position)
    {
        EntityRegistry entities = Match.Simulation.Entities;
        EntityId entity = Match.UnitFactory.Create(Match.Services.UnitDefinitions[id], position, own ? Player : Opponent);
        entities.SetComponent(entity, entities.GetComponent<WorldTransform>(entity) with { Rotation = front.Ground.Facing(own, .5f) });
        if (entities.HasComponent<AirMovement>(entity)) TakeOff(entity, position, BattleGround.Forward(own));
        // Nobody fires until the battle starts.
        var hold = new FirePolicyState(FirePolicy.HoldFire);
        if (entities.HasComponent<FirePolicyState>(entity)) entities.SetComponent(entity, hold);
        else entities.AddComponent(entity, hold);
        front.Units.Add(new(entity, own, id, position));
        return entity;
    }

    // Everything starts in the air with full tanks and full racks.
    private void TakeOff(EntityId entity, Vector3 position, Vector3 forward)
    {
        EntityRegistry entities = Match.Simulation.Entities;
        bool jet = IsJet(entity);
        entities.SetComponent(entity, AirMovementState.At(position) with { HeadingRadians = MathF.Atan2(forward.X, forward.Z), Height = jet ? FlightHeight.High : FlightHeight.Low, Velocity = jet ? forward * 100 : default });
        if (entities.TryGetComponent(entity, out UnitFuelState fuel)) Fill(fuel.InventoryId, ResourceIds.Fuel);
        if (entities.TryGetComponent(entity, out AmmunitionState ammunition)) Fill(ammunition.InventoryId, ResourceIds.Ammunition);

        void Fill(InventoryId stock, ResourceId resource) => Match.Inventories.Add(stock, resource, Match.Inventories.GetAddableQuantity(stock, resource, 1_000));
    }

    /// <summary>Rows of works, each pair joined by a belt of eight parts. Places that are taken stay empty.</summary>
    private void BuildIndustry(Front front)
    {
        const int Columns = 3, BeltParts = 8;
        const float RowMeters = 26, ColumnMeters = 122, BeltMeters = 8;
        Vector3 middle = front.Ground.Target - BattleGround.Forward(true) * IndustryDistanceMeters;
        int parts = 0, buildings = 0;
        for (int line = 0; parts < BattleTheatrePlan.PartsPerFront; line++)
        {
            if (line == 400) throw new InvalidOperationException("The map has no room for the industry of a front.");
            // From the middle outwards: 0, 1, -1, 2, -2, ...
            int row = line / Columns;
            float z = middle.Z + (row % 2 == 0 ? -row / 2 : row / 2 + 1) * RowMeters;
            float x = middle.X + (line % Columns - 1) * ColumnMeters;
            for (int i = 0; i < 2 && parts < BattleTheatrePlan.PartsPerFront; i++)
                if (Building(Buildings[(buildings + front.Index) % Buildings.Length], new(x + i * (BeltParts * BeltMeters + 24), z)))
                { buildings++; parts++; }
            for (int i = 0; i < BeltParts && parts < BattleTheatrePlan.PartsPerFront; i++)
                if (Belt(new(x + 16 + i * BeltMeters, z))) parts++;
        }

        bool Building(BuildingId id, Vector2 point)
        {
            if (!front.Ground.TryUse(point, 11.5f, out Vector3 position)) return false;
            BuildingDefinition definition = Match.Services.BuildingDefinitions[id];
            Add(new(position + Vector3.UnitY * definition.Footprint.Height * .5f, Quaternion.Identity,
                new(definition.Footprint.Width, definition.Footprint.Height, definition.Footprint.Depth)), definition.VisualId,
                ControllableEntityCategory.Building, out EntityId entity);
            Match.Simulation.Entities.AddComponent(entity, new CompletedBuilding(id, Player, SimulationTick.Zero));
            BuildingCombatInitialization.Initialize(Match.Simulation.Entities, entity, definition);
            return true;
        }

        bool Belt(Vector2 point)
        {
            if (!front.Ground.TryUse(point, 3.9f, out Vector3 position)) return false;
            var placement = new ConveyorPlacement(ConveyorModule.Standard, position, BuildingOrientation.East, 0);
            Add(new(placement.Bounds.Center, placement.Rotation, new Vector3(18) * placement.LocalScale), 1,
                ControllableEntityCategory.Logistics, out EntityId entity);
            EntityRegistry entities = Match.Simulation.Entities;
            entities.AddComponent(entity, new ConveyorPiece(Player, placement, 0));
            double capacity = ConveyorSimulationSystem.Capacity(placement.Module);
            entities.AddComponent(entity, new ConveyorFlowState(Match.Inventories.CreateInventory(
                new InventorySpecification(capacity, ConveyorSimulationSystem.EligibleResources)), capacity));
            entities.AddComponent(entity, new PowerConsumer(2));
            entities.AddComponent(entity, HealthState.Full(200));
            return true;
        }

        void Add(WorldTransform transform, uint visual, ControllableEntityCategory category, out EntityId entity)
        {
            EntityRegistry entities = Match.Simulation.Entities;
            entity = entities.CreateEntity();
            entities.AddComponent(entity, transform);
            entities.AddComponent(entity, new VisualIdentity(visual));
            entities.AddComponent(entity, new ControllableEntity(Player, category));
        }
    }

    /// <summary>Settled places far from both bases and from each other, as a short round trip.</summary>
    private static Vector2[] SelectFronts(BattlefieldDefinition map, int count)
    {
        float width = (float)map.Metadata.WidthMeters, height = (float)map.Metadata.HeightMeters;
        List<Vector2> candidates = [.. map.Settlement.Places.Select(place => new Vector2(place.X, place.Z) / 1000)
            .Where(place => place.X > EdgeMeters && place.Y > EdgeMeters && place.X < width - EdgeMeters && place.Y < height - EdgeMeters &&
                map.Starts.All(start => Vector2.Distance(place, new(start.CommandCorePosition.X, start.CommandCorePosition.Z)) > MinimumStartDistanceMeters))];
        if (candidates.Count < count) throw new InvalidOperationException($"The map has {candidates.Count} places for {count} fronts.");
        // Spread them: always take the place that is farthest from all chosen ones.
        List<Vector2> chosen = [candidates.MinBy(place => Vector2.Distance(place, new(width / 2, height / 2)))];
        while (chosen.Count < count) chosen.Add(candidates.MaxBy(place => chosen.Min(other => Vector2.Distance(place, other))));
        List<Vector2> route = [chosen[0]];
        while (route.Count < count) route.Add(chosen.Except(route).MinBy(place => Vector2.Distance(place, route[^1])));
        return [.. route];
    }

    private sealed class Front(MatchRuntime match, Vector2 target, uint seed, ChunkDecorationSnapshot scenery)
    {
        internal int Index { get; } = (int)seed;
        internal BattleGround Ground { get; } = new(match, target, seed, scenery);
        internal List<Vector3> Wrecks { get; } = [];
        internal List<Vector3> Vehicles { get; } = [];
        internal List<Deployed> Units { get; } = [];
    }

    private readonly record struct Deployed(EntityId Entity, bool Own, UnitId Id, Vector3 Position);

    private sealed class TimedExtractor(ISimulationTickObserver extractor) : ISimulationTickObserver
    {
        internal TimeSpan Last { get; private set; }

        public void OnTickCompleted(SimulationContext context)
        {
            long start = Stopwatch.GetTimestamp();
            extractor.OnTickCompleted(context);
            Last = Stopwatch.GetElapsedTime(start);
        }
    }
}
