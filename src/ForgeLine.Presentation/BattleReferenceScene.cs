using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Frozen battles on the settled Central Divide map: a village, open farmland and a crowded town. Houses, streets,
/// fields and trees come from the map. Units stand in a real match, so owner marks and sight are the ones a player sees.
/// Every visual change of the battlefield is compared and measured with these three pictures.
/// </summary>
internal static class BattleReferenceScene
{
    private const int Version = 1;
    /// <summary>Lets smoke and fire reach their full size before the picture is taken.</summary>
    private const ulong BurnTicks = 140;
    /// <summary>Long enough for both sides to find each other.</summary>
    private const ulong SightTicks = 20;
    private const int MaximumWaitTicks = 40, MaximumMoves = 6;
    private const float MinimumStartDistanceMeters = 350;
    private static readonly PlayerId Player = new(1), Opponent = new(2);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    private static readonly UnitId[] Vehicles =
        [UnitIds.MainBattleTank, UnitIds.MainBattleTank, UnitIds.ScoutVehicle, UnitIds.MainBattleTank, UnitIds.MobileArtillery];

    private static readonly VfxEffectKind[] Bursts =
        [VfxEffectKind.ExplosionMedium, VfxEffectKind.MuzzleTankCannon, VfxEffectKind.ImpactExplosive, VfxEffectKind.DestructionDustCloud, VfxEffectKind.ExplosionVehicle];

    private static readonly VfxEffectKind[] Fires =
        [VfxEffectKind.PersistentHeavySmoke, VfxEffectKind.PersistentFire, VfxEffectKind.DestructionSmokePlume];

    // One capture run asks for several scenes of the same map.
    private static readonly Lazy<MatchComposition> Composition = new(() => ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey));

    /// <param name="Width">Half the length of the front in meters.</param>
    /// <param name="Depth">How far each side reaches back from the front in meters.</param>
    internal readonly record struct Plan(int Squads, int Vehicles, int Effects, int Wrecks, int Trenches, int Marks, float Width, float Depth);

    internal static bool Contains(VisualReferenceSceneKind kind) =>
        kind is >= VisualReferenceSceneKind.BattleVillage and <= VisualReferenceSceneKind.BattleStress;

    internal static Plan GetPlan(VisualReferenceSceneKind kind) => kind switch
    {
        VisualReferenceSceneKind.BattleVillage => new(24, 8, 18, 4, 0, 26, 44, 40),
        VisualReferenceSceneKind.BattleOpenField => new(10, 22, 16, 6, 10, 60, 90, 70),
        VisualReferenceSceneKind.BattleStress => new(200, 80, 60, 12, 0, 120, 105, 80),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal static VisualReferenceScene Create(VisualReferenceSceneKind kind, RuntimeAssetCatalog? assets)
    {
        Plan plan = GetPlan(kind);
        MatchComposition composition = Composition.Value;
        using MatchRuntime match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(
            MatchScenarioProfile.Gameplay, VisualReferenceScene.Seed, composition: composition) with
        {
            Participants = CentralDivideScenario.CreateDefaultParticipants(false, false)
        });
        var snapshots = new PresentationSnapshotBuffer();
        var gateway = new PlayerCommandGateway(match.Simulation, match.Services.BuildingCommands, match.BattlefieldRuntime.MatchStateEntity);
        match.Simulation.RegisterTickObserver(new PresentationExtractor(snapshots,
            new PresentationExtractionContext(match, Player, new PresentationInteractionState(), gateway), assets,
            new ChunkDecorationProvider(AuthoredGroundDetail.Create(match.Battlefield, match.Terrain))));
        match.Simulation.RunTicks(BurnTicks);

        var ground = new Ground(match, SelectTarget(kind, match.Battlefield), (uint)kind + 1);
        EntityRegistry entities = match.Simulation.Entities;
        // Trenches first: they need the longest free places and define the front of the open field.
        for (int i = 0; i < plan.Trenches; i++)
        {
            BuildingDefinition trench = match.Services.BuildingDefinitions[BuildingIds.Trench];
            bool own = i % 2 == 0;
            Vector3 position = ground.Place(own, (i / 2 - (plan.Trenches / 2 - 1) * .5f) * 9, 22, 4);
            EntityId entity = entities.CreateEntity();
            entities.AddComponent(entity, new WorldTransform(position + Vector3.UnitY * trench.Footprint.Height * .5f, ground.Facing(own),
                new(trench.Footprint.Width, trench.Footprint.Height, trench.Footprint.Depth)));
            entities.AddComponent(entity, new VisualIdentity(trench.VisualId));
            entities.AddComponent(entity, new CompletedBuilding(BuildingIds.Trench, own ? Player : Opponent, SimulationTick.Zero));
            entities.AddComponent(entity, new ControllableEntity(own ? Player : Opponent, ControllableEntityCategory.Building));
        }
        var wrecks = new List<Vector3>();
        for (int i = 0; i < plan.Wrecks; i++)
        {
            UnitDefinition definition = match.Services.UnitDefinitions[Vehicles[i % Vehicles.Length]];
            bool own = i % 2 != 0;
            Vector3 position = ground.Scatter(own, plan.Width * .7f, plan.Depth * .4f, 6);
            wrecks.Add(position);
            EntityId entity = entities.CreateEntity();
            entities.AddComponent(entity, new WorldTransform(position + Vector3.UnitY * definition.Movement.HeightOffset,
                ground.Facing(own, 1.2f), definition.VisualScale));
            entities.AddComponent(entity, new VisualIdentity(definition.VisualId));
            entities.AddComponent(entity, new UnitWreckPresentationIdentity(definition.Id, new(1)));
        }
        var vehicles = new List<Vector3>();
        var opponents = new List<(EntityId Entity, UnitId Unit)>();
        for (int i = 0; i < plan.Vehicles; i++) vehicles.Add(Unit(Vehicles[i / 2 % Vehicles.Length], i, 6));
        for (int i = 0; i < plan.Squads; i++) Unit(i % 8 < 6 ? UnitIds.RifleSquad : UnitIds.CombatEngineer, i, 3.2f);
        PresentationSnapshot snapshot = Observe(SightTicks);
        // Sensors check only a few targets per tick, so in a crowd single opponents drop out for a moment.
        for (int wait = 0; wait < MaximumWaitTicks && Hidden().Length > 0; wait++) snapshot = Observe(1);
        // A fold of the ground can hide an opponent for good. It gets another place.
        for (int round = 0; round < MaximumMoves && Hidden() is { Length: > 0 } hidden; round++)
        {
            foreach (var item in hidden)
            {
                opponents.Remove(item);
                entities.DestroyEntity(item.Entity);
                Unit(item.Unit, 1, 3.2f);
            }
            snapshot = Observe(1);
            for (int wait = 0; wait < MaximumWaitTicks && Hidden().Length > 0; wait++) snapshot = Observe(1);
        }

        // The number of effects is part of the scene. Effects of the match itself would change it.
        List<RenderInstance> instances = [.. snapshot.Instances.ToArray().Where(instance => !instance.VfxFeature.IsSpecified)];
        AddEffects(instances, plan, ground, wrecks, vehicles, snapshot.Tick);
        var marks = new GroundMarkField();
        for (int i = 0; i < plan.Marks; i++)
        {
            Vector3 position = ground.Scatter(i % 2 == 0, plan.Width, plan.Depth, 0);
            if (!match.Terrain.TrySampleNormal(position.X, position.Z, out Vector3 normal)) continue;
            marks.Add(i % 3 == 0 ? new(GroundMarkKind.Scorch, position, Vector3.Normalize(normal), 3.5f, .8f)
                : new(GroundMarkKind.Crater, position, Vector3.Normalize(normal), 2.5f + i % 4, .9f));
        }
        GroundMarkSnapshot groundMarks = marks.Capture();
        PresentationSnapshot battle = new(snapshot.Tick, snapshot.TickDuration, snapshot.SimulationEntityCount, instances.ToArray(),
            snapshot.Intelligence, snapshot.SessionId, snapshot.PlayerExperience, playerActions: snapshot.PlayerActions,
            vfxMetrics: snapshot.VfxMetrics, strategicOverlay: snapshot.StrategicOverlay)
        {
            ChunkDecorations = snapshot.ChunkDecorations, DecalMetrics = snapshot.DecalMetrics, GroundMarks = groundMarks
        };
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            kind, version = Version, composition.Key, composition.Identity, ground.Target, instances,
            marks = groundMarks.Chunks.Select(chunk => chunk.Marks.ToArray())
        }, JsonOptions)));
        TerrainPresentationProfile surface = AuthoredGroundDetail.CreateTerrainProfile(match.Battlefield, match.Terrain, assets);
        return new(kind, ground.Target, battle, default, fingerprint)
        {
            Map = new(surface.Water?.Ground ?? match.Terrain, surface),
            // An empty overlay keeps the reference selection rings away.
            Overlay = new(new DebugDraw { Enabled = true }, default, StrategicOverlayMode.None)
        };

        Vector3 Unit(UnitId id, int index, float clearance)
        {
            UnitDefinition definition = match.Services.UnitDefinitions[id];
            bool own = index % 2 == 0;
            Vector3 position = ground.Scatter(own, plan.Width, plan.Depth, clearance);
            EntityId entity = match.UnitFactory.Create(definition, position, own ? Player : Opponent);
            entities.SetComponent(entity, entities.GetComponent<WorldTransform>(entity) with { Rotation = ground.Facing(own, .5f) });
            // Nobody falls while the picture is set up. The shots in it are effects.
            var policy = new FirePolicyState(FirePolicy.HoldFire);
            if (entities.HasComponent<FirePolicyState>(entity)) entities.SetComponent(entity, policy);
            else entities.AddComponent(entity, policy);
            if (!own) opponents.Add((entity, id));
            return position;
        }

        PresentationSnapshot Observe(ulong ticks)
        {
            match.Simulation.RunTicks(ticks);
            return snapshots.TryReadLatest(out PresentationSnapshot? latest)
                ? latest : throw new InvalidOperationException("The battle published no snapshot.");
        }

        (EntityId Entity, UnitId Unit)[] Hidden()
        {
            HashSet<EntityId> seen = [.. snapshot.Instances.ToArray().Select(instance => instance.Entity)];
            return [.. opponents.Where(item => !seen.Contains(item.Entity))];
        }
    }

    private static void AddEffects(List<RenderInstance> instances, in Plan plan, Ground ground, List<Vector3> wrecks,
        List<Vector3> vehicles, SimulationTick tick)
    {
        uint identity = 0xC000_0000;
        for (int i = 0; i < plan.Effects; i++)
        {
            // Half of the effects burn on: first on the wrecks, then in the open. The others have just started.
            bool continuous = i % 2 == 0;
            VfxEffectKind kind = continuous ? Fires[i / 2 % Fires.Length] : Bursts[i / 2 % Bursts.Length];
            Vector3 position = kind == VfxEffectKind.MuzzleTankCannon ? vehicles[i % vehicles.Count] + Vector3.UnitY * 1.8f + Ground.Forward(i % vehicles.Count % 2 == 0) * 5
                : continuous && i / 2 < wrecks.Count ? wrecks[i / 2] + Vector3.UnitY
                : ground.Scatter(i % 4 < 2, plan.Width, plan.Depth, 0) + Vector3.UnitY * .5f;
            EntityId entity = new(identity++, 1);
            instances.Add(new(entity, new(position, Quaternion.Identity, VfxPresentationCatalog.Get(kind).BaseScale), new(1),
                RenderMaterialHandle.Default, RenderVisibilityMask.World, (uint)kind,
                VfxFeature: new(kind, ((ulong)entity.Generation << 32) | entity.Index, entity.Generation, continuous,
                    continuous ? 1 : tick.Value)));
        }
    }

    /// <summary>The place of the wanted kind with the most scenery around it, away from both bases.</summary>
    private static Vector2 SelectTarget(VisualReferenceSceneKind kind, BattlefieldDefinition map)
    {
        SettlementPlan settlement = map.Settlement;
        bool field = kind == VisualReferenceSceneKind.BattleOpenField;
        SettlementKind place = kind == VisualReferenceSceneKind.BattleVillage ? SettlementKind.Village : SettlementKind.Town;
        IEnumerable<Vector2> candidates = field
            ? settlement.Grounds.Where(ground => ground.Kind == SettlementGroundKind.Field).Select(ground => new Vector2(ground.X, ground.Z) / 1000)
            : settlement.Places.Where(item => item.Kind == place).Select(item => new Vector2(item.X, item.Z) / 1000);
        return candidates.Where(candidate => map.Starts.All(start =>
                Vector2.Distance(candidate, new(start.CommandCorePosition.X, start.CommandCorePosition.Z)) > MinimumStartDistanceMeters))
            .MaxBy(candidate => settlement.Objects.Count(item => Vector2.Distance(new Vector2(item.X, item.Z) / 1000, candidate) < 90 &&
                (field ? SettlementCatalog.Models[item.Model].Role is SettlementRole.Crop or SettlementRole.Tree or SettlementRole.Hedge
                    : SettlementCatalog.Models[item.Model].Role == SettlementRole.Building)));
    }

    /// <summary>Free places on both sides of a front that runs across the picture.</summary>
    private sealed class Ground
    {
        private const float NoMansLandMeters = 9;
        private static readonly Vector2 Across = Vector2.Normalize(new(1, -1)), Ahead = Vector2.Normalize(new(1, 1));
        private readonly MatchRuntime _match;
        private readonly AxisAlignedBounds[] _obstacles;
        private readonly List<(Vector2 Position, float Radius)> _used = [];
        private uint _state;

        internal Ground(MatchRuntime match, Vector2 target, uint seed)
        {
            _match = match;
            _state = seed * 0x9E37_79B9;
            Target = Height(target);
            _obstacles = [.. match.Battlefield.StaticNavigationObstacles.Where(o => o.Maximum.X > target.X - 400 && o.Minimum.X < target.X + 400 &&
                o.Maximum.Z > target.Y - 400 && o.Minimum.Z < target.Y + 400)];
        }

        internal Vector3 Target { get; }

        internal static Vector3 Forward(bool own) => new Vector3(Ahead.X, 0, Ahead.Y) * (own ? 1 : -1);

        internal Quaternion Facing(bool own, float spread = 0) => Quaternion.CreateFromAxisAngle(Vector3.UnitY,
            MathF.PI * (own ? .25f : 1.25f) + (Next() - .5f) * 2 * spread);

        /// <summary>A place at the given distance along the front and behind it. It moves along until it is free.</summary>
        internal Vector3 Place(bool own, float along, float behind, float clearance)
        {
            for (int step = 0; step < 40; step++)
                if (TryUse(own, along, behind + step * 2, clearance, out Vector3 position)) return position;
            throw new InvalidOperationException("The battle has no free place for its field works.");
        }

        /// <summary>A random free place. Most lie near the middle of the front.</summary>
        internal Vector3 Scatter(bool own, float width, float depth, float clearance)
        {
            for (int attempt = 0; attempt < 4_000; attempt++)
            {
                // A crowded front grows instead of failing.
                float growth = 1 + attempt / 1_000f;
                float along = (Next() + Next() - 1) * width * growth, behind = NoMansLandMeters + Next() * Next() * depth * growth;
                if (TryUse(own, along, behind, clearance, out Vector3 position)) return position;
            }
            throw new InvalidOperationException("The battle has no free place left.");
        }

        private bool TryUse(bool own, float along, float behind, float clearance, out Vector3 position)
        {
            Vector2 point = new Vector2(Target.X, Target.Z) + Across * along - Ahead * (own ? behind : -behind);
            position = default;
            if (!_match.Terrain.TrySampleHeight(point.X, point.Y, out _)) return false;
            if (clearance > 0)
            {
                foreach (AxisAlignedBounds o in _obstacles)
                    if (point.X > o.Minimum.X - clearance && point.X < o.Maximum.X + clearance &&
                        point.Y > o.Minimum.Z - clearance && point.Y < o.Maximum.Z + clearance) return false;
                foreach (var (other, radius) in _used)
                    if (Vector2.Distance(other, point) < radius + clearance) return false;
                _used.Add((point, clearance));
            }
            position = Height(point);
            return true;
        }

        private Vector3 Height(Vector2 point) => _match.Terrain.TrySampleHeight(point.X, point.Y, out float height)
            ? new(point.X, height, point.Y) : throw new InvalidOperationException("The battle lies outside the terrain.");

        private float Next()
        {
            _state ^= _state << 13; _state ^= _state >> 17; _state ^= _state << 5;
            return (_state & 0xFFFF) / 65536f;
        }
    }
}
