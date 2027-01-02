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
    private const int Version = 2;
    /// <summary>Lets smoke and fire reach their full size before the picture is taken.</summary>
    private const ulong BurnTicks = 140;
    /// <summary>Long enough for both sides to find each other.</summary>
    private const ulong SightTicks = 20;
    private const int MaximumWaitTicks = 40, MaximumMoves = 12;
    private const float MinimumStartDistanceMeters = 350;
    private static readonly PlayerId Player = new(1), Opponent = new(2);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    internal static readonly UnitId[] Vehicles =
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

    internal static VisualReferenceScene Create(VisualReferenceSceneKind kind, RuntimeAssetCatalog? assets, string? biomeProfileId = null)
    {
        Plan plan = GetPlan(kind);
        MatchComposition composition = Composition.Value;
        using MatchRuntime match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(
            MatchScenarioProfile.Gameplay, VisualReferenceScene.Seed, composition: composition) with
        {
            Participants = CentralDivideScenario.CreateDefaultParticipants(false, false)
        });
        // The country around the map belongs to the picture, as in a match. The map is small, so its border is often in sight.
        TerrainPresentationProfile surface = AuthoredGroundDetail.CreateTerrainProfile(match.Battlefield, match.Terrain, assets, biomeProfileId: biomeProfileId)
            .WithSurroundings(match.Terrain);
        var snapshots = new PresentationSnapshotBuffer();
        var gateway = new PlayerCommandGateway(match.Simulation, match.Services.BuildingCommands, match.BattlefieldRuntime.MatchStateEntity);
        match.Simulation.RegisterTickObserver(new PresentationExtractor(snapshots,
            new PresentationExtractionContext(match, Player, new PresentationInteractionState(), gateway), assets,
            new ChunkDecorationProvider(AuthoredGroundDetail.Create(match.Battlefield, match.Terrain, surface)), surface));
        match.Simulation.RunTicks(BurnTicks);

        var ground = new BattleGround(match, SelectTarget(kind, match.Battlefield), (uint)kind + 1);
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
        // A house or a fold of the ground can hide an opponent for good. It gets another place, beside one that can be seen.
        for (int round = 0; round < MaximumMoves && Hidden() is { Length: > 0 } hidden; round++)
        {
            Vector3[] seen = [.. opponents.Except(hidden).Select(item => entities.GetComponent<WorldTransform>(item.Entity).Position)];
            for (int i = 0; i < hidden.Length; i++)
            {
                (EntityId Entity, UnitId Unit) item = hidden[i];
                opponents.Remove(item);
                entities.DestroyEntity(item.Entity);
                Unit(item.Unit, 1, 3.2f, seen.Length == 0 ? null : ground.Beside(seen[(i + round) % seen.Length], 3.2f));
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
            ChunkDecorations = snapshot.ChunkDecorations, SettlementDamage = snapshot.SettlementDamage, SceneryBreaks = snapshot.SceneryBreaks,
            DecalMetrics = snapshot.DecalMetrics, GroundMarks = groundMarks
        };
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            kind, version = Version, composition.Key, composition.Identity, ground.Target, instances,
            marks = groundMarks.Chunks.Select(chunk => chunk.Marks.ToArray())
        }, JsonOptions)));
        return new(kind, ground.Target, battle, default, fingerprint)
        {
            Map = new(surface.Water?.Ground ?? match.Terrain, surface, match.Battlefield),
            // An empty overlay keeps the reference selection rings away.
            Overlay = new(new DebugDraw { Enabled = true }, default, StrategicOverlayMode.None)
        };

        Vector3 Unit(UnitId id, int index, float clearance, Vector3? place = null)
        {
            UnitDefinition definition = match.Services.UnitDefinitions[id];
            bool own = index % 2 == 0;
            Vector3 position = place ?? ground.Scatter(own, plan.Width, plan.Depth, clearance);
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

    internal static void AddEffects(List<RenderInstance> instances, in Plan plan, BattleGround ground, List<Vector3> wrecks,
        List<Vector3> vehicles, SimulationTick tick, uint identity = 0xC000_0000)
    {
        for (int i = 0; i < plan.Effects; i++)
        {
            // Half of the effects burn on: first on the wrecks, then in the open. The others have just started.
            bool continuous = i % 2 == 0;
            VfxEffectKind kind = continuous ? Fires[i / 2 % Fires.Length] : Bursts[i / 2 % Bursts.Length];
            Vector3 position = kind == VfxEffectKind.MuzzleTankCannon ? vehicles[i % vehicles.Count] + Vector3.UnitY * 1.8f + BattleGround.Forward(i % vehicles.Count % 2 == 0) * 5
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
}
