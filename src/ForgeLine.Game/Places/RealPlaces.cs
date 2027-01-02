using ForgeLine.World;

namespace ForgeLine.Game;

/// <param name="Name">The English name.</param>
/// <param name="Sha256">The identity of the compiled place.</param>
/// <param name="Climates">What the place can look like, with the usual climate first.</param>
/// <param name="Minutes">How long a match usually takes.</param>
/// <param name="Credit">Who made the data. It stands beside the preview.</param>
public sealed record RealPlace(string Id, string Name, string Country, string Sha256, IReadOnlyList<string> Climates, (int From, int To) Minutes, string Credit, int Version = RealPlaces.CurrentVersion)
{
    public string FileName => Version == 1 ? Id + PlacePackage.Extension : $"{Id}.v{Version}{PlacePackage.Extension}";

    /// <summary>The name of the match on this place in a climate. Saves and replays store it.</summary>
    public string KeyFor(string climate) => climate == BiomeProfiles.Temperate ? $"place.{Id}.v{Version}" : $"place.{Id}.{climate.Split('.')[1]}.v{Version}";
}

/// <summary>The real places of the game. Each one is compiled by <c>ForgeLine.MapCompiler --compile-place</c> and shipped with the game.</summary>
public static class RealPlaces
{
    private const string Credit = "© OpenStreetMap contributors (ODbL), Overture Maps, Geobasis NRW";

    /// <summary>Version 2 has amounts that fit the size and contested resources in fields.</summary>
    public const int CurrentVersion = 2;

    public static IReadOnlyList<RealPlace> All { get; } =
    [
        new("cologne", "Cologne", "Germany", "9e8809754fc70ce4c7c080860d530acffb7778d3652c5b8bfdfee4a0a3b97d1d", [BiomeProfiles.Temperate, BiomeProfiles.Autumn, BiomeProfiles.Winter], (60, 90), Credit),
        new("ruhrort", "Duisburg-Ruhrort", "Germany", "c268b1744870674e46831f57769dfc3eb6d02e12a7414e82e4879dc681912260", [BiomeProfiles.Temperate, BiomeProfiles.Autumn, BiomeProfiles.Winter], (60, 90), Credit),
        new("rur-reservoir", "Rur Reservoir", "Germany", "999320aca4e81b4e4ba5016fff0d82d4e282c5d85417b0ebb7969e41b0b45fdb", [BiomeProfiles.Temperate, BiomeProfiles.Autumn, BiomeProfiles.Winter], (60, 90), Credit)
    ];

    /// <summary>The places before the resource fields. They stay registered for saves and replays, but are no longer offered.</summary>
    public static IReadOnlyList<RealPlace> Older { get; } =
    [
        new("cologne", "Cologne", "Germany", "87074025f854efc5ccaea98a5d4c2b8450122b0df55bac8254fbd6a8459df5b9", [BiomeProfiles.Temperate, BiomeProfiles.Autumn, BiomeProfiles.Winter], (60, 90), Credit, 1),
        new("ruhrort", "Duisburg-Ruhrort", "Germany", "f033cdbecbfa036e78d08ce2dac80fd6f6a40c39d2f2343d84676d028c1675d0", [BiomeProfiles.Temperate, BiomeProfiles.Autumn, BiomeProfiles.Winter], (60, 90), Credit, 1),
        new("rur-reservoir", "Rur Reservoir", "Germany", "e1501089d3ddbbae882af732398e7de15065820ddb3c36df10f2ed944c789dc6", [BiomeProfiles.Temperate, BiomeProfiles.Autumn, BiomeProfiles.Winter], (60, 90), Credit, 1)
    ];

    internal static IEnumerable<ScenarioDescriptor> Descriptors => Older.Concat(All).SelectMany(static place => place.Climates.Select(climate =>
        new ScenarioDescriptor(place.KeyFor(climate), place.Name, place.FileName,
            new(PlacePackage.KeyOf(place.Id), place.Version, place.Sha256, PlacePackage.TerrainVersion, ScenarioContentIdentity.DirectorateKey, ScenarioRegistry.CentralDivideContentSha256,
                ScenarioContentIdentity.StartRule, ScenarioContentIdentity.ObjectiveRule))
        { Place = place, BiomeProfileId = BiomeProfiles.ToChoice(climate) }));
}
