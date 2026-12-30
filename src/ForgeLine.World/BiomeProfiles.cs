namespace ForgeLine.World;

/// <summary>
/// The climate of a map. It only changes the picture: ground, plants, buildings, light, weather and uniforms. Movement,
/// sight, cover and resources are the same everywhere.
/// </summary>
public static class BiomeProfiles
{
    /// <summary>The climate of every map that names none. It is never written, so older maps keep their identity.</summary>
    public const string Temperate = "biome.temperate.v1";
    public const string Winter = "biome.winter.v1";
    public const string Autumn = "biome.autumn.v1";
    public const string Desert = "biome.desert.v1";

    public static IReadOnlyList<string> All { get; } = [Temperate, Winter, Autumn, Desert];

    /// <summary>True for no name and for each climate except the temperate one, which has to be left out.</summary>
    public static bool IsValidChoice(string? id) => id is null or Winter or Autumn or Desert;

    /// <summary>What a map stores for a climate: nothing for the temperate one.</summary>
    public static string? ToChoice(string id) => id == Temperate ? null : IsValidChoice(id) ? id
        : throw new ArgumentException("Unknown biome profile: " + id, nameof(id));

    public static string Resolve(string? choice) => IsValidChoice(choice) ? choice ?? Temperate
        : throw new ArgumentException("Unknown biome profile: " + choice, nameof(choice));
}
