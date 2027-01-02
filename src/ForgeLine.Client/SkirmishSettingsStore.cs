using System.Text.Json;
using System.Text.Json.Serialization;
using ForgeLine.UI;

namespace ForgeLine.Client;

internal sealed record SkirmishChoice(string Seed, SeededSkirmishOptions Options);
internal sealed record SkirmishSettings(SkirmishChoice? Last, IReadOnlyList<SkirmishFavorite> Favorites);

/// <summary>The last choices for a generated map and the saved maps, in one small file beside the saves.</summary>
internal sealed class SkirmishSettingsStore(string path)
{
    internal const string FileName = "map-choices.json";
    private const int Version = 2, OldDepositsVersion = 1, MaximumBytes = 64 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true, IgnoreReadOnlyProperties = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    private sealed record Content(int FormatVersion, SkirmishChoice? Last, IReadOnlyList<SkirmishFavorite>? Favorites);

    /// <summary>What can be read. A damaged file or entry never keeps the menu from opening.</summary>
    internal SkirmishSettings Load()
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > MaximumBytes) return new(null, []);
            var content = JsonSerializer.Deserialize<Content>(File.ReadAllBytes(path), JsonOptions);
            if (content is not { FormatVersion: Version or OldDepositsVersion }) return new(null, []);
            // Maps saved before the resource fields stay the maps that the player wanted to find again.
            if (content.FormatVersion == OldDepositsVersion)
                content = content with { Favorites = [.. (content.Favorites ?? []).Where(static favorite => favorite is { Options: not null }).Select(static favorite => favorite with { Options = favorite.Options with { OldDeposits = true } })] };
            return new(content.Last is { Options.IsValid: true } last && SeededSkirmishModel.TryParseSeed(last.Seed, out _) ? last : null,
                [.. (content.Favorites ?? []).Where(static favorite => favorite is { IsValid: true })]);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Console.Error.WriteLine("[map:choices-unreadable] " + error.Message);
            return new(null, []);
        }
    }

    internal void Save(SkirmishSettings settings)
    {
        string temporary = path + ".tmp";
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } directory) Directory.CreateDirectory(directory);
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(new Content(Version, settings.Last, settings.Favorites), JsonOptions));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Console.Error.WriteLine("[map:choices-not-saved] " + error.Message); }
    }
}
