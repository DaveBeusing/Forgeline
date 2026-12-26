using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Presentation;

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
        kind is >= VisualReferenceSceneKind.MapCentralDivide and <= VisualReferenceSceneKind.MapGenerated;

    internal static VisualReferenceScene Create(VisualReferenceSceneKind kind, RuntimeAssetCatalog? assets, CancellationToken token = default)
    {
        IChunkDecorationProvider? decorations = null;
        TerrainPresentationProfile? profile = null;
        MatchComposition composition;
        switch (kind)
        {
            case VisualReferenceSceneKind.MapCentralDivide:
                composition = ScenarioRegistry.Default.Resolve(CentralDivideScenario.CompositionKey);
                break;
            case VisualReferenceSceneKind.MapSplitBasin:
                composition = ScenarioRegistry.Default.Resolve(SplitBasinBattlefield.CompositionKey);
                break;
            case VisualReferenceSceneKind.MapGenerated:
                // The package is only looked at, never stored, so it needs no real asset identity.
                GeneratedMapPackage package = GeneratedMapCompiler.Compile(new GeneratedMapRecipe(), new string('0', 64), token);
                composition = package.CreateComposition();
                decorations = ClientGeneratedMapStore.CreateDecorations(package, token);
                profile = ClientGeneratedMapStore.CreateTerrainProfile(package, assets);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }

        using MatchRuntime match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(
            MatchScenarioProfile.Gameplay, VisualReferenceScene.Seed, composition: composition) with
        {
            Participants = CentralDivideScenario.CreateDefaultParticipants(false, false)
        }, token);
        decorations ??= new ChunkDecorationProvider(AuthoredGroundDetail.Create(match.Battlefield, match.Terrain, token));
        profile ??= match.Battlefield.Settlement.Objects.Count > 0
            ? AuthoredGroundDetail.CreateTerrainProfile(match.Battlefield, assets) : TerrainPresentationProfile.CreateCentralDivide(assets);

        var snapshots = new PresentationSnapshotBuffer();
        var gateway = new PlayerCommandGateway(match.Simulation, match.Services.BuildingCommands,
            match.BattlefieldRuntime.MatchStateEntity);
        match.Simulation.RegisterTickObserver(new PresentationExtractor(snapshots,
            new PresentationExtractionContext(match, Player, new PresentationInteractionState(), gateway), assets, decorations));
        match.Simulation.RunTicks(2, token);
        if (!snapshots.TryReadLatest(out PresentationSnapshot? snapshot))
            throw new InvalidOperationException("The map published no snapshot.");

        var target = match.Battlefield.Starts.Single(start => start.Player == Player).CommandCorePosition;
        if (match.Terrain.TrySampleHeight(target.X, target.Z, out float ground)) target.Y = ground;
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            kind, version = 1, composition.Key, composition.Identity, target, instances = snapshot.Instances.ToArray()
        }, JsonOptions)));
        return new(kind, target, snapshot, default, fingerprint) { Map = new(match.Terrain, profile) };
    }
}
