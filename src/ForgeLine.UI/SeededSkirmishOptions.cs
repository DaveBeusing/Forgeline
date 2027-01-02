using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.UI;

/// <summary>Landscape of a generated map. The last one is nature without settlements.</summary>
public enum SeededSkirmishProfile { Countryside, Town, Industrial, Temperate }
/// <summary>Climate of a generated map. It only changes the picture.</summary>
public enum SeededSkirmishClimate { Summer, Winter, Autumn, Desert }
/// <summary>The water of a generated map: rivers in the order of their number, or a sea along one border.</summary>
public enum SeededSkirmishWater { NoRiver, OneRiver, TwoRivers, Coast }
public enum SeededSkirmishSettlements { FewSettlements, NormalSettlements, ManySettlements }
public enum SeededSkirmishForest { LightForest, NormalForest, DenseForest }
public enum SeededSkirmishHills { FlatLand, NormalHills, HighHills }
/// <summary>Where the bases stand. The seed decides for a random start.</summary>
public enum SeededSkirmishStarts { OppositeStarts, CornerStarts, RandomStarts }

/// <summary>Everything that a player chooses for a generated map, except the seed. Equal choices and equal seeds give equal maps.</summary>
public sealed record SeededSkirmishOptions
{
    public static IReadOnlyList<int> Sizes { get; } = Array.AsReadOnly([8, 12, 16, 24, 32]);

    public int SizeInChunks { get; init; } = 12;
    public SeededSkirmishProfile Profile { get; init; }
    public SeededSkirmishSettlements Settlements { get; init; } = SeededSkirmishSettlements.NormalSettlements;
    public SeededSkirmishClimate Climate { get; init; }
    public SeededSkirmishForest Forest { get; init; } = SeededSkirmishForest.NormalForest;
    public SeededSkirmishHills Hills { get; init; } = SeededSkirmishHills.NormalHills;
    public SeededSkirmishWater Water { get; init; }
    public SeededSkirmishStarts Starts { get; init; }

    /// <summary>A favorite from before the resource fields keeps its map. New choices never set this.</summary>
    public bool OldDeposits { get; init; }

    /// <summary>The five presets by the key of their name.</summary>
    public static IReadOnlyList<(string Key, SeededSkirmishOptions Options)> Presets { get; } = Array.AsReadOnly<(string, SeededSkirmishOptions)>(
    [
        ("PresetOpenLand", new() { SizeInChunks = 12, Settlements = SeededSkirmishSettlements.FewSettlements, Forest = SeededSkirmishForest.LightForest, Hills = SeededSkirmishHills.FlatLand }),
        ("PresetRiverTowns", new() { SizeInChunks = 12, Profile = SeededSkirmishProfile.Town, Climate = SeededSkirmishClimate.Autumn, Water = SeededSkirmishWater.OneRiver }),
        ("PresetWinterForest", new() { SizeInChunks = 12, Settlements = SeededSkirmishSettlements.FewSettlements, Climate = SeededSkirmishClimate.Winter, Forest = SeededSkirmishForest.DenseForest,
            Hills = SeededSkirmishHills.HighHills, Starts = SeededSkirmishStarts.CornerStarts }),
        ("PresetFactories", new() { SizeInChunks = 16, Profile = SeededSkirmishProfile.Industrial, Settlements = SeededSkirmishSettlements.ManySettlements, Forest = SeededSkirmishForest.LightForest,
            Water = SeededSkirmishWater.TwoRivers }),
        ("PresetDesert", new() { SizeInChunks = 16, Climate = SeededSkirmishClimate.Desert, Forest = SeededSkirmishForest.LightForest, Hills = SeededSkirmishHills.HighHills, Starts = SeededSkirmishStarts.RandomStarts })
    ]);

    /// <summary>The key of the preset with exactly these choices, or null.</summary>
    public string? Preset
    {
        get
        {
            foreach (var (key, options) in Presets) if (options == this) return key;
            return null;
        }
    }

    /// <summary>On a coast both bases have the same way to the sea, so they always stand on opposite sides.</summary>
    public bool ChoosesStarts => Water != SeededSkirmishWater.Coast;

    public bool HasSettlements => Profile != SeededSkirmishProfile.Temperate;

    public bool IsValid => Sizes.Contains(SizeInChunks) && Enum.IsDefined(Profile) && Enum.IsDefined(Settlements) && Enum.IsDefined(Climate) &&
        Enum.IsDefined(Forest) && Enum.IsDefined(Hills) && Enum.IsDefined(Water) && Enum.IsDefined(Starts);

    public GeneratedMapRecipe CreateRecipe(ulong seed)
    {
        if (!IsValid) throw new InvalidOperationException("The choices for a generated map are out of range.");
        var defaults = new GeneratedMapRecipe();
        bool corners = Starts == SeededSkirmishStarts.CornerStarts || Starts == SeededSkirmishStarts.RandomStarts && (seed * 0x9E3779B97F4A7C15UL >> 63) != 0;
        var recipe = defaults with
        {
            Terrain = defaults.Terrain with
            {
                Generation = defaults.Terrain.Generation with { Seed = seed },
                HillHeightMillimeters = Hills switch { SeededSkirmishHills.FlatLand => 8_000, SeededSkirmishHills.HighHills => 26_000, _ => defaults.Terrain.HillHeightMillimeters },
                RidgeHeightMillimeters = Hills switch { SeededSkirmishHills.FlatLand => 8_000, SeededSkirmishHills.HighHills => 34_000, _ => defaults.Terrain.RidgeHeightMillimeters }
            },
            ScatterProfileId = EnvironmentScatterProfile.TemperateWoodsId,
            ScatterDensityPermille = Forest switch { SeededSkirmishForest.LightForest => 350, SeededSkirmishForest.DenseForest => 1_000, _ => 650 },
            BiomeProfileId = Climate switch
            {
                SeededSkirmishClimate.Winter => BiomeProfiles.Winter,
                SeededSkirmishClimate.Autumn => BiomeProfiles.Autumn,
                SeededSkirmishClimate.Desert => BiomeProfiles.Desert,
                _ => null
            },
            SettlementProfileId = Profile switch
            {
                // The desert has villages and towns of its own. Factories look the same everywhere.
                SeededSkirmishProfile.Countryside when Climate == SeededSkirmishClimate.Desert => SettlementGenerator.DesertProfile,
                SeededSkirmishProfile.Town when Climate == SeededSkirmishClimate.Desert => SettlementGenerator.DesertTownProfile,
                SeededSkirmishProfile.Countryside => SettlementGenerator.CountrysideProfile,
                SeededSkirmishProfile.Town => SettlementGenerator.TownProfile,
                SeededSkirmishProfile.Industrial => SettlementGenerator.IndustrialProfile,
                _ => null
            },
            CompositionProfileId = HasSettlements ? MapCompositionProfiles.Strongholds : null,
            SettlementDensityPermille = !HasSettlements ? null : Settlements switch
            {
                SeededSkirmishSettlements.FewSettlements => 500, SeededSkirmishSettlements.ManySettlements => 1_750, _ => null
            }
        };
        recipe = recipe.WithSize(SizeInChunks, SizeInChunks).WithRivers(Water == SeededSkirmishWater.Coast ? 0 : (int)Water).WithCornerStarts(corners);
        if (Water == SeededSkirmishWater.Coast) recipe = recipe.WithCoast();
        else if (!OldDeposits) recipe = recipe.WithFields();
        recipe.Validate();
        return recipe;
    }
}

/// <summary>A map that the player wants to find again.</summary>
public sealed record SkirmishFavorite(string Name, string Seed, SeededSkirmishOptions Options)
{
    public const int MaximumNameLength = 24;
    public bool IsValid => IsName(Name) && SeededSkirmishModel.TryParseSeed(Seed, out _) && Options is { IsValid: true };
    /// <summary>Letters and digits of the western alphabets and a few signs, which every font of the game has.</summary>
    public static bool IsNameCharacter(char character) => character is ' ' or '-' or '_' or '.' or '\'' || character < 0x100 && char.IsLetterOrDigit(character);
    private static bool IsName(string? name) => name is { Length: >= 1 and <= MaximumNameLength } && name.Trim().Length == name.Length && name.All(IsNameCharacter);
}
