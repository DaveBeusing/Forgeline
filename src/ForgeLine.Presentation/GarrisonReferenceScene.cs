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

/// <summary>An apartment block with three squads and a house with one, in a town of a real match. An enemy squad comes along the street.
/// In the other scene an enemy squad holds the block, and two squads are about to storm it.</summary>
internal static class GarrisonReferenceScene
{
    private const int Ticks = 90;
    private static readonly PlayerId Player = new(1), Enemy = new(2);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    internal static VisualReferenceScene Create(RuntimeAssetCatalog? assets, VisualReferenceSceneKind kind)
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
        (Stronghold block, GarrisonPlace blockPlace, Stronghold house, GarrisonPlace housePlace) = FindPair(match);

        bool assault = kind == VisualReferenceSceneKind.AssaultedHouse;
        var attackers = new List<EntityId>();
        if (assault) for (int i = 0; i < 2; i++) Enter(blockPlace, block, i, Enemy);
        else for (int i = 0; i < 3; i++) Enter(blockPlace, block, i, Player);
        Enter(housePlace, house, 0, Player);
        Vector2 middle = block.Door + block.Outward * (assault ? -6 : 1);
        for (int tick = 0; tick < Ticks; tick++)
        {
            if (tick == Ticks / 2 && assault)
                for (int i = 0; i < 2; i++)
                {
                    Vector2 along = new(block.Outward.Y, -block.Outward.X);
                    EntityId attacker = match.UnitFactory.Create(match.Services.UnitDefinitions[UnitIds.RifleSquad], Ground(block.Door + block.Outward * 30 + along * (i * 12 - 6)), Player);
                    entities.SetComponent(attacker, new FirePolicyState(FirePolicy.HoldFire));
                    attackers.Add(attacker);
                }
            else if (tick == Ticks / 2)
            {
                EntityId enemy = match.UnitFactory.Create(match.Services.UnitDefinitions[UnitIds.RifleSquad], Ground(block.Door + block.Outward * 45), Enemy);
                entities.SetComponent(enemy, new FirePolicyState(FirePolicy.HoldFire));
            }
            match.Simulation.AdvanceOneTick();
        }
        if (!snapshots.TryReadLatest(out PresentationSnapshot? snapshot)) throw new InvalidOperationException("The match published no snapshot.");
        Vector3 view = Ground(middle) + Vector3.UnitY * 5;
        StrongholdSnapshot strongholds = snapshot.Strongholds;
        // The effects of the match belong to other moments than the picture.
        snapshot = new(snapshot.Tick, snapshot.TickDuration, snapshot.SimulationEntityCount,
            [.. snapshot.Instances.ToArray().Where(static instance => !instance.VfxFeature.IsSpecified)], snapshot.Intelligence, snapshot.SessionId,
            snapshot.PlayerExperience, playerActions: snapshot.PlayerActions, vfxMetrics: snapshot.VfxMetrics, strategicOverlay: snapshot.StrategicOverlay)
        {
            ChunkDecorations = snapshot.ChunkDecorations, DecalMetrics = snapshot.DecalMetrics, Strongholds = strongholds
        };
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { kind, version = 1, composition.Key, composition.Identity, view, instances = snapshot.Instances.ToArray() }, JsonOptions)));
        TerrainPresentationProfile surface = AuthoredGroundDetail.CreateTerrainProfile(match.Battlefield, match.Terrain, assets);
        var badges = new DebugDraw { Enabled = true };
        StrongholdView? target = assault ? strongholds.Places.First(item => item.Place == blockPlace) : null;
        strongholds.Draw(badges, target, target is null ? null : strongholds.ExpectAssault(target, attackers));
        return new(kind, view, snapshot, default, fingerprint)
        {
            Map = new(surface.Water?.Ground ?? match.Terrain, surface, match.Battlefield),
            Overlay = new(badges, default, StrategicOverlayMode.None)
        };

        Vector3 Ground(Vector2 place) => match.Terrain.TrySampleHeight(place.X, place.Y, out float height)
            ? new(place.X, height, place.Y) : throw new InvalidOperationException("The squads stand outside the map.");

        void Enter(GarrisonPlace place, in Stronghold home, int number, PlayerId owner)
        {
            Vector2 side = new(home.Outward.Y, -home.Outward.X);
            EntityId squad = match.UnitFactory.Create(match.Services.UnitDefinitions[UnitIds.RifleSquad], Ground(home.Door + home.Outward * 3 + side * (number * 2 - 2)), owner);
            // Nobody shoots before the player gives the order.
            if (assault) entities.SetComponent(squad, new FirePolicyState(FirePolicy.HoldFire));
            entities.AddComponent(squad, new GarrisonOrder(place, owner, match.Simulation.CurrentTick, default, default));
        }
    }

    /// <summary>The apartment block with a flat roof and a small house that stand closest together.</summary>
    private static (Stronghold Block, GarrisonPlace BlockPlace, Stronghold House, GarrisonPlace HousePlace) FindPair(MatchRuntime match)
    {
        var blocks = new List<(Stronghold Home, GarrisonPlace Place)>();
        var houses = new List<(Stronghold Home, GarrisonPlace Place)>();
        foreach (int index in match.Services.Garrisons.Houses.Order())
        {
            GarrisonPlace place = GarrisonPlace.OfHouse(index);
            string name = SettlementCatalog.Models[match.Battlefield.Settlement.Objects[index].Model].Name;
            if (!match.Services.Garrisons.TryDescribe(match.Simulation.Entities, place, out Stronghold home)) continue;
            if (home.Capacity >= 3 && name.StartsWith("apartment", StringComparison.Ordinal) && HouseWindows.Of(name)?.Roof is not null) blocks.Add((home, place));
            else if (name.StartsWith("house", StringComparison.Ordinal) && HouseWindows.Of(name) is { Windows.Length: > 3 }) houses.Add((home, place));
        }
        if (blocks.Count == 0 || houses.Count == 0) throw new InvalidOperationException("The map has no town with an apartment block and a house.");
        return (from block in blocks from house in houses
                orderby Vector2.Distance(block.Home.Walls.Middle, house.Home.Walls.Middle)
                select (block.Home, block.Place, house.Home, house.Place)).First();
    }
}
