using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Presentation;
using ForgeLine.World;

namespace ForgeLine.Client;

/// <summary>
/// Whole maps for reference captures: ground, ground detail, roads and the first player's base, loaded the
/// way a match loads them. One map per kind: both authored maps and one generated map.
/// </summary>
internal static class MapReferenceScene
{
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };
    private static readonly PlayerId Player = new(1);

    internal static bool Contains(VisualReferenceSceneKind kind) =>
        kind is >= VisualReferenceSceneKind.MapCentralDivide and <= VisualReferenceSceneKind.MapGenerated or VisualReferenceSceneKind.MapForest or VisualReferenceSceneKind.MapFields or VisualReferenceSceneKind.MapRiver or VisualReferenceSceneKind.MapCoast;

    internal static bool IsGenerated(VisualReferenceSceneKind kind) =>
        kind is VisualReferenceSceneKind.MapGenerated or VisualReferenceSceneKind.MapForest or VisualReferenceSceneKind.MapFields or VisualReferenceSceneKind.MapRiver or VisualReferenceSceneKind.MapCoast;

    /// <summary>The place with the most trees on one side and the fewest on the other, away from the map border.</summary>
    private static Vector3 FindForestEdge(GeneratedMapPackage package)
    {
        const float Cell = 32;
        WorldGenerationRecipe grid = package.Manifest.Recipe.Terrain.Generation;
        int columns = grid.WidthInChunks * 8, rows = grid.HeightInChunks * 8;
        var trees = new int[columns, rows];
        for (int z = 0; z < grid.HeightInChunks; z++)
        for (int x = 0; x < grid.WidthInChunks; x++)
        {
            EnvironmentScatterChunk chunk = package.GenerateDecoration(new(x, z));
            foreach (ScatterInstance item in chunk.Instances)
                if (item.Classification == ScatterClassification.Tree)
                    trees[x * 8 + item.LocalXMillimeters / 32_000, z * 8 + item.LocalZMillimeters / 32_000]++;
        }
        (int Score, int X, int Z) best = (int.MinValue, 0, 0);
        for (int z = 12; z < rows - 12; z++)
        for (int x = 12; x < columns - 12; x++)
        {
            int score = 0;
            for (int dx = -3; dx <= 3; dx++)
                for (int dz = 1; dz <= 3; dz++) score += Math.Min(trees[x + dx, z - dz], 12) - 2 * trees[x + dx, z + dz];
            if (score > best.Score) best = (score, x, z);
        }
        return new((best.X + .5f) * Cell, 0, best.Z * Cell);
    }

    /// <summary>A picture shows one moment. These are the moments before it, in which every unit came along a soft bend, so that its tracks are there.</summary>
    internal static IEnumerable<PresentationSnapshot> Approach(PresentationSnapshot last)
    {
        const int Steps = 80;
        RenderInstance[] units = [.. last.Instances.ToArray().Where(item => item.UnitFeature.IsSpecified)];
        for (int step = Steps; step > 0; step--)
            yield return new(last.Tick, last.TickDuration, units.Length, [.. units.Select(unit =>
            {
                float turn = step / (float)Steps * .9f;
                Vector3 way = Vector3.Transform(new(MathF.Cos(turn) * 60 - 60, 0, -step), unit.Transform.Rotation);
                return unit with { Transform = unit.Transform with { Position = unit.Transform.Position + way, Rotation = unit.Transform.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn) } };
            })], sessionId: last.SessionId);
    }

    /// <summary>Between a beach and the bank beside it.</summary>
    private static Vector3 FindShore(MapCoast coast)
    {
        CoastStretch beach = coast.Stretches.Last(stretch => stretch.Shore == CoastShore.Beach);
        float x = coast.WidthMeters / 2 + beach.FromMeters + (beach.ToMeters - beach.FromMeters) * .25f;
        return new(x, 0, coast.ToZ(coast.ReachAt(x)));
    }

    /// <summary>The middle of the first desert village, which has no fields around it.</summary>
    private static Vector3 FindYards(SettlementPlan plan)
    {
        SettlementPlace village = plan.Places.First(place => place.Kind == SettlementKind.Village);
        return new(village.X / 1000f, 0, village.Z / 1000f);
    }

    internal static VisualReferenceScene Create(VisualReferenceSceneKind kind, RuntimeAssetCatalog? assets, string? biomeProfileId = null, CancellationToken token = default)
    {
        TerrainPresentationProfile? profile = null;
        GeneratedMapPackage? generated = null;
        MatchComposition composition;
        Vector3? focus = null;
        switch (kind)
        {
            case VisualReferenceSceneKind.MapCentralDivide:
                composition = ScenarioRegistry.Default.Resolve(CentralDivideScenario.CompositionKey);
                break;
            case VisualReferenceSceneKind.MapSplitBasin:
                composition = ScenarioRegistry.Default.Resolve(SplitBasinBattlefield.CompositionKey);
                break;
            case VisualReferenceSceneKind.MapGenerated:
            case VisualReferenceSceneKind.MapForest:
            case VisualReferenceSceneKind.MapFields:
            case VisualReferenceSceneKind.MapRiver:
            case VisualReferenceSceneKind.MapCoast:
                bool desert = biomeProfileId == BiomeProfiles.Desert;
                // The package is only looked at, never stored, so it needs no real asset identity.
                GeneratedMapRecipe recipe = kind != VisualReferenceSceneKind.MapGenerated
                    ? new() { ScatterProfileId = EnvironmentScatterProfile.TemperateWoodsId, SettlementProfileId = desert ? SettlementGenerator.DesertProfile : SettlementGenerator.CountrysideProfile, BiomeProfileId = biomeProfileId }
                    : new() { BiomeProfileId = biomeProfileId };
                if (kind == VisualReferenceSceneKind.MapRiver) recipe = recipe.WithRivers(1);
                if (kind == VisualReferenceSceneKind.MapCoast) recipe = recipe.WithCoast();
                GeneratedMapPackage package = GeneratedMapCompiler.Compile(recipe, new string('0', 64), token);
                composition = package.CreateComposition();
                generated = package;
                profile = ClientGeneratedMapStore.CreateTerrainProfile(package, assets);
                if (kind == VisualReferenceSceneKind.MapRiver) focus = package.Definition.Crossings[0].Position;
                if (kind == VisualReferenceSceneKind.MapCoast) focus = FindShore(package.Definition.Coast!);
                if (kind == VisualReferenceSceneKind.MapForest) focus = FindForestEdge(package);
                if (kind == VisualReferenceSceneKind.MapFields) focus = desert ? FindYards(package.Definition.Settlement) : SettlementFields.FindHarvest(package.Definition.Settlement);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }

        using MatchRuntime match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(
            MatchScenarioProfile.Gameplay, VisualReferenceScene.Seed, composition: composition) with
        {
            Participants = CentralDivideScenario.CreateDefaultParticipants(false, false)
        }, token);
        profile ??= AuthoredGroundDetail.CreateTerrainProfile(match.Battlefield, match.Terrain, assets);

        profile = profile.WithSurroundings(match.Terrain);
        IChunkDecorationProvider decorations = generated is not null ? ClientGeneratedMapStore.CreateDecorations(generated, profile, token) :
            new ChunkDecorationProvider(AuthoredGroundDetail.Create(match.Battlefield, match.Terrain, profile, token));

        var snapshots = new PresentationSnapshotBuffer();
        var gateway = new PlayerCommandGateway(match.Simulation, match.Services.BuildingCommands,
            match.BattlefieldRuntime.MatchStateEntity);
        match.Simulation.RegisterTickObserver(new PresentationExtractor(snapshots,
            new PresentationExtractionContext(match, Player, new PresentationInteractionState(), gateway), assets, decorations, profile));
        match.Simulation.RunTicks(2, token);
        if (!snapshots.TryReadLatest(out PresentationSnapshot? snapshot))
            throw new InvalidOperationException("The map published no snapshot.");

        var target = match.Battlefield.Starts.Single(start => start.Player == Player).CommandCorePosition;
        if (focus is { } place) target = place;
        if (match.Terrain.TrySampleHeight(target.X, target.Z, out float ground)) target.Y = ground;
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            kind, version = 1, composition.Key, composition.Identity, target, instances = snapshot.Instances.ToArray()
        }, JsonOptions)));
        return new(kind, target, snapshot, default, fingerprint) { Map = new(profile.Water?.Ground ?? match.Terrain, profile, match.Battlefield) };
    }
}
