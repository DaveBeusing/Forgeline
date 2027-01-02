using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.Presentation;
using ForgeLine.World;

namespace ForgeLine.Client;

/// <summary>Draws the sheet of a map from the finished map itself, never from the choices that led to it.</summary>
internal static class GeneratedMapPreview
{
    internal static readonly Vector4 Ore = new(.80f, .84f, .88f, 1), Volatiles = new(1, .72f, .30f, 1), Silicates = new(.62f, .55f, .92f, 1), RareElements = new(.36f, .90f, .66f, 1),
        Own = new(.471f, .784f, .918f, 1), Opponent = new(1, .459f, .396f, 1);

    internal static MapPreviewPicture Create(GeneratedMapPackage package, CancellationToken token, RuntimeAssetCatalog? assets = null)
    {
        TerrainPresentationProfile profile = ClientGeneratedMapStore.CreateTerrainProfile(package, assets);
        return Create(package.Definition, package.CreateTerrain(), profile, ClientGeneratedMapStore.CreateDecorations(package, profile, token));
    }

    internal static MapPreviewPicture Create(MatchComposition composition, CancellationToken token, RuntimeAssetCatalog? assets = null)
    {
        TerrainWorld terrain = composition.CreateTerrain(composition.Battlefield);
        TerrainPresentationProfile profile = AuthoredGroundDetail.CreateTerrainProfile(composition.Battlefield, terrain, assets, composition.Place);
        MapPreviewPicture picture = Create(composition.Battlefield, terrain, profile, new ChunkDecorationProvider(AuthoredGroundDetail.Create(composition.Battlefield, terrain, profile, token)));
        return composition.Place is null ? picture : picture with { CityShare = CityShare(composition.Battlefield) };
    }

    /// <summary>The share of squares of 64 m that have a house. Streets and yards between the houses belong to the city.</summary>
    internal static float CityShare(BattlefieldDefinition map)
    {
        const int square = 64_000;
        int columns = (int)map.Metadata.WidthMeters / 64, rows = (int)map.Metadata.HeightMeters / 64;
        var built = new HashSet<(int, int)>();
        foreach (SettlementObject item in map.Settlement.Objects)
            if (SettlementCatalog.Models[item.Model].Role == SettlementRole.Building) built.Add((item.X / square, item.Z / square));
        return (float)built.Count / (columns * rows);
    }

    private static MapPreviewPicture Create(BattlefieldDefinition map, TerrainWorld terrain, TerrainPresentationProfile profile, IChunkDecorationProvider scenery)
    {
        float width = map.Metadata.WidthMeters, depth = map.Metadata.HeightMeters;
        var scale = new Vector2(1 / width, 1 / depth);
        var marks = new List<MapPreviewMark>();
        foreach (var deposit in map.Resources)
            marks.Add(new(new Vector2(deposit.Center.X, deposit.Center.Z) * scale, .014f,
                deposit.ResourceId == ResourceIds.FerrousOre ? Ore : deposit.ResourceId == ResourceIds.Volatiles ? Volatiles : deposit.ResourceId == ResourceIds.RareElements ? RareElements : Silicates));
        foreach (var start in map.Starts)
            marks.Add(new(new Vector2(start.CommandCorePosition.X, start.CommandCorePosition.Z) * scale, .05f,
                start.Player.Value == 1 ? Own : Opponent, start.Player.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return new(MapChart.Create(map, terrain, profile, scenery), width, depth, marks, map.Crossings.Count,
            map.Settlement.Objects.Count(item => SettlementCatalog.Models[item.Model].Role == SettlementRole.Building), map.Resources.Count, map.TerrainVisual.BiomeProfileId);
    }
}

/// <summary>
/// The sheets of the maps that the menus show. One after the other is painted in the background, and the last few are kept.
/// A map that cannot be read has no sheet, and the page says so in the place of the picture.
/// </summary>
internal sealed class ClientMapSheets(ClientGeneratedMapStore? generated, RuntimeAssetCatalog? assets = null)
{
    private const int Kept = 6;
    private readonly List<(string Key, Task<MapPreviewPicture?> Sheet)> _sheets = [];
    private Task _last = Task.CompletedTask;

    /// <summary>The sheet if it is finished. The first call starts the painting.</summary>
    internal MapPreviewPicture? Find(string? compositionKey, string? manifestSha256 = null)
    {
        if ((manifestSha256 ?? compositionKey) is not { } key) return null;
        int at = _sheets.FindIndex(item => item.Key == key);
        if (at < 0)
        {
            if (_sheets.Count == Kept) _sheets.RemoveAt(0);
            Task<MapPreviewPicture?> sheet = _last.ContinueWith(_ => Paint(compositionKey, manifestSha256), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            _last = sheet;
            _sheets.Add((key, sheet));
            return null;
        }
        return _sheets[at].Sheet is { IsCompletedSuccessfully: true } done ? done.Result : null;
    }

    private MapPreviewPicture? Paint(string? compositionKey, string? manifest)
    {
        try
        {
            return manifest is null ? GeneratedMapPreview.Create(ScenarioRegistry.Default.Resolve(compositionKey!), default, assets) :
                generated is null ? null : GeneratedMapPreview.Create(generated.Load(manifest, default), default, assets);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or KeyNotFoundException)
        {
            Console.Error.WriteLine($"[map:sheet-failed] {error.Message}");
            return null;
        }
    }
}
