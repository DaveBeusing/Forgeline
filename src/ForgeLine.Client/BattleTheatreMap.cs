using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Presentation;
using ForgeLine.World;

namespace ForgeLine.Client;

/// <summary>Generates the map of the large reference battle and fills it with both armies.</summary>
internal static class BattleTheatreMap
{
    private const ulong Seed = 585;

    internal static VisualReferenceScene CreateScene(RuntimeAssetCatalog? assets, CancellationToken token = default)
    {
        using BattleTheatre theatre = Create(assets, token: token);
        return theatre.Freeze();
    }

    internal static BattleTheatre Create(RuntimeAssetCatalog? assets, int scale = 1, bool background = false,
        CancellationToken token = default)
    {
        var plan = new BattleTheatrePlan(scale);
        var defaults = new GeneratedMapRecipe();
        // The package is only looked at, never stored, so it needs no real asset identity.
        GeneratedMapPackage package = GeneratedMapCompiler.Compile(defaults with
        {
            Terrain = defaults.Terrain with
            {
                Generation = defaults.Terrain.Generation with
                { Seed = Seed, WidthInChunks = plan.MapSizeInChunks, HeightInChunks = plan.MapSizeInChunks }
            },
            SettlementProfileId = SettlementGenerator.TownProfile
        }, new string('0', 64), token);
        var ground = ClientGeneratedMapStore.CreateTerrainProfile(package, assets).WithSurroundings(package.CreateTerrain());
        return new(plan, package.CreateComposition(), ClientGeneratedMapStore.CreateDecorations(package, ground, token), ground, assets, background, token);
    }
}
