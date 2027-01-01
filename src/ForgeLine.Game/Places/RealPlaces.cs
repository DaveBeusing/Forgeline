using ForgeLine.World;

namespace ForgeLine.Game;

/// <param name="Name">The English name.</param>
/// <param name="Sha256">The identity of the compiled place.</param>
/// <param name="Climates">What the place can look like, with the usual climate first.</param>
/// <param name="Minutes">How long a match usually takes.</param>
/// <param name="Credit">Who made the data. It stands beside the preview.</param>
public sealed record RealPlace(string Id, string Name, string Country, string Sha256, IReadOnlyList<string> Climates, (int From, int To) Minutes, string Credit)
{
    /// <summary>The name of the match on this place in a climate. Saves and replays store it.</summary>
    public string KeyFor(string climate) => climate == BiomeProfiles.Temperate ? $"place.{Id}.v1" : $"place.{Id}.{climate.Split('.')[1]}.v1";
}

/// <summary>The real places of the game. Each one is compiled by <c>ForgeLine.MapCompiler --compile-place</c> and shipped with the game.</summary>
public static class RealPlaces
{
    private const string Credit = "© OpenStreetMap contributors (ODbL), Overture Maps, Geobasis NRW";

    public static IReadOnlyList<RealPlace> All { get; } =
    [
        new("cologne", "Cologne", "Germany", "09c9e800e18e6a416a4cf8a026358a976d5cee101678bd49dfa59002db64154a", [BiomeProfiles.Temperate, BiomeProfiles.Autumn, BiomeProfiles.Winter], (60, 90), Credit),
        new("ruhrort", "Duisburg-Ruhrort", "Germany", "da1a6d5a6ee80452d1c7265a40e4d05b66a1d5c23591b7a466f0f4de7dd2f40a", [BiomeProfiles.Temperate, BiomeProfiles.Autumn, BiomeProfiles.Winter], (60, 90), Credit),
        new("rur-reservoir", "Rur Reservoir", "Germany", "dec34a084315cfe7a911071e1d9e2117aa481255d4cf2996ea9e390814f4356e", [BiomeProfiles.Temperate, BiomeProfiles.Autumn, BiomeProfiles.Winter], (60, 90), Credit)
    ];

    internal static IEnumerable<ScenarioDescriptor> Descriptors => All.SelectMany(static place => place.Climates.Select(climate =>
        new ScenarioDescriptor(place.KeyFor(climate), place.Name, place.Id + PlacePackage.Extension,
            new(PlacePackage.KeyOf(place.Id), 1, place.Sha256, PlacePackage.TerrainVersion, ScenarioContentIdentity.DirectorateKey, ScenarioRegistry.CentralDivideContentSha256,
                ScenarioContentIdentity.StartRule, ScenarioContentIdentity.ObjectiveRule))
        { Place = place, BiomeProfileId = BiomeProfiles.ToChoice(climate) }));
}
