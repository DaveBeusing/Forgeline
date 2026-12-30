using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Presentation.Squads;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Five squads of a real match in a village: one marches along the street, one stands behind a house, one in a trench, one
/// in the open, and one has just lost two soldiers.
/// </summary>
internal static class SquadReferenceScene
{
    private const int Ticks = 160, LossTicks = 40;
    private const float MarchMetersPerTick = .09f, Reach = 34;
    private static readonly PlayerId Player = new(1);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    internal static VisualReferenceScene Create(RuntimeAssetCatalog? assets)
    {
        MatchComposition composition = ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey);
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
        EntityRegistry entities = match.Simulation.Entities;
        (Vector2 street, Vector2 along, Vector2 wall) = FindStreet(match);
        var used = new List<Vector2>();
        (Vector2 Middle, float Radius)[] scenery = [.. match.Battlefield.Settlement.Objects
            .Where(static item => SettlementCatalog.Models[item.Model].Role != SettlementRole.Crop).Select(static item => GroundBox.Of(item))
            .Where(box => Vector2.Distance(box.Middle, street) < Reach * 2).Select(static box => (box.Middle, MathF.Max(box.Half.X, box.Half.Y)))];

        used.Add(wall);
        Squad(wall, street - wall);
        Vector2 target = (street + wall) * .5f;

        BuildingDefinition trench = match.Services.BuildingDefinitions[BuildingIds.Trench];
        Vector2 dug = Free(6);
        EntityId work = entities.CreateEntity();
        entities.AddComponent(work, new WorldTransform(Ground(dug) + Vector3.UnitY * trench.Footprint.Height * .5f, Look(along) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2),
            new(trench.Footprint.Width, trench.Footprint.Height, trench.Footprint.Depth)));
        entities.AddComponent(work, new VisualIdentity(trench.VisualId));
        entities.AddComponent(work, new CompletedBuilding(BuildingIds.Trench, Player, SimulationTick.Zero));
        entities.AddComponent(work, new Fortification(FortificationKind.Trench));
        entities.AddComponent(work, new ControllableEntity(Player, ControllableEntityCategory.Building));
        Squad(dug, street - dug);
        Squad(Free(4), along);
        EntityId losing = Squad(Free(4), along);
        Vector2 start = street - along * (Ticks * MarchMetersPerTick * .8f);
        EntityId marching = Squad(start, along);
        for (int tick = 0; tick < Ticks; tick++)
        {
            WorldTransform transform = entities.GetComponent<WorldTransform>(marching);
            float height = transform.Position.Y - Ground(Flat(transform.Position)).Y;
            entities.SetComponent(marching, transform with { Position = Ground(start + along * (tick * MarchMetersPerTick)) + Vector3.UnitY * height });
            if (tick == Ticks - LossTicks)
            {
                double maximum = entities.GetComponent<HealthState>(losing).Maximum;
                entities.SetComponent(losing, new HealthState(maximum * .5, maximum));
            }
            match.Simulation.AdvanceOneTick();
        }
        if (!snapshots.TryReadLatest(out PresentationSnapshot? snapshot)) throw new InvalidOperationException("The match published no snapshot.");
        Vector3 view = Ground(target);
        // The effects of the match belong to other moments than the picture.
        snapshot = new(snapshot.Tick, snapshot.TickDuration, snapshot.SimulationEntityCount,
            [.. snapshot.Instances.ToArray().Where(static instance => !instance.VfxFeature.IsSpecified)], snapshot.Intelligence, snapshot.SessionId,
            snapshot.PlayerExperience, playerActions: snapshot.PlayerActions, vfxMetrics: snapshot.VfxMetrics, strategicOverlay: snapshot.StrategicOverlay)
        {
            ChunkDecorations = snapshot.ChunkDecorations, DecalMetrics = snapshot.DecalMetrics
        };
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { kind = VisualReferenceSceneKind.SquadFormations, version = 1, composition.Key, composition.Identity, view, instances = snapshot.Instances.ToArray() }, JsonOptions)));
        TerrainPresentationProfile surface = AuthoredGroundDetail.CreateTerrainProfile(match.Battlefield, match.Terrain, assets);
        return new(VisualReferenceSceneKind.SquadFormations, view, snapshot, default, fingerprint)
        {
            Map = new(surface.Water?.Ground ?? match.Terrain, surface, match.Battlefield),
            // An empty overlay keeps the reference selection rings away.
            Overlay = new(new DebugDraw { Enabled = true }, default, StrategicOverlayMode.None)
        };

        Vector3 Ground(Vector2 place) => match.Terrain.TrySampleHeight(place.X, place.Y, out float height)
            ? new(place.X, height, place.Y) : throw new InvalidOperationException("The squads stand outside the map.");

        EntityId Squad(Vector2 place, Vector2 look)
        {
            EntityId entity = match.UnitFactory.Create(match.Services.UnitDefinitions[UnitIds.RifleSquad], Ground(place), Player);
            entities.SetComponent(entity, entities.GetComponent<WorldTransform>(entity) with { Rotation = Look(look) });
            return entity;
        }

        // The free place nearest to the middle of the picture, away from the street and from the other squads.
        Vector2 Free(float room)
        {
            for (float distance = 6; distance < Reach; distance += 1)
                for (int i = 0; i < 24; i++)
                {
                    (float sine, float cosine) = MathF.SinCos(i * MathF.Tau / 24);
                    Vector2 place = target + new Vector2(sine, cosine) * distance, away = place - street;
                    if (MathF.Abs(away.X * along.Y - away.Y * along.X) < 4 + room || used.Any(other => Vector2.Distance(other, place) < 9) ||
                        scenery.Any(item => Vector2.Distance(item.Middle, place) < item.Radius + room)) continue;
                    used.Add(place);
                    return place;
                }
            throw new InvalidOperationException("The village has no room for the squads.");
        }
    }

    private static Quaternion Look(Vector2 ahead) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(ahead.X, ahead.Y));

    /// <summary>A place on a village street, its direction, and a place at the long wall of the house next to it.</summary>
    private static (Vector2 Street, Vector2 Along, Vector2 Wall) FindStreet(MatchRuntime match)
    {
        SettlementPlan settlement = match.Battlefield.Settlement;
        Vector2[] villages = [.. settlement.Places.Where(static place => place.Kind == SettlementKind.Village).Select(static place => new Vector2(place.X, place.Z) / 1000)];
        GroundBox[] houses = [.. match.Services.SettlementBuildings.Buildings.Select(house => GroundBox.Of(settlement.Objects[house.ObjectIndex]))
            .Where(static house => MathF.Max(house.Half.X, house.Half.Y) is > 3.5f and < 9)];
        (Vector2 Street, Vector2 Along, Vector2 Wall) best = default;
        float longest = 0;
        foreach (var street in settlement.Streets)
        {
            Vector2 way = street.End - street.Start;
            float length = way.Length();
            if (length < 40 || !villages.Any(village => Vector2.Distance(village, (street.Start + street.End) * .5f) < 120)) continue;
            way /= length;
            foreach (GroundBox house in houses)
            {
                float at = Vector2.Dot(house.Middle - street.Start, way);
                if (at < 18 || at > length - 8) continue;
                Vector2 place = street.Start + way * at, local = house.ToLocal(place);
                bool across = house.Half.X >= house.Half.Y;
                float side = across ? house.Half.X : house.Half.Y, away = MathF.Abs(across ? local.Y : local.X) - (across ? house.Half.Y : house.Half.X);
                if (away is < 5 or > 14 || side <= longest) continue;
                longest = side;
                best = (place, way, house.ToWorld(across ? new(0, MathF.CopySign(house.Half.Y + 1.2f, local.Y)) : new(MathF.CopySign(house.Half.X + 1.2f, local.X), 0)));
            }
        }
        return longest > 0 ? best : throw new InvalidOperationException("The map has no village street with a house.");
    }

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);
}
