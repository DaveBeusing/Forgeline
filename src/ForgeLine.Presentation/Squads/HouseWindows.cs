using System.Numerics;
using System.Text.Json;

namespace ForgeLine.Presentation.Squads;

/// <summary>A window of a house model.</summary>
/// <param name="Place">Middle of its lower edge in metres from the middle (x, z) and the lower edge (y) of the model.</param>
/// <param name="Out">Direction (x, z) in which one looks out.</param>
internal readonly record struct HouseWindow(Vector3 Place, Vector2 Out);

/// <summary>The windows and the flat roofs of the settlement models. build/Author-Settlement.py writes them together with the models.</summary>
internal sealed class HouseWindows
{
    private static readonly Lazy<IReadOnlyDictionary<string, HouseWindows>> All = new(Load);

    internal required HouseWindow[] Windows { get; init; }
    /// <summary>The nearest and the farthest corner (x, z) of a flat roof inside its edge.</summary>
    internal (Vector2 From, Vector2 To, float Height)? Roof { get; init; }

    internal static HouseWindows? Of(string model) => All.Value.GetValueOrDefault(model);

    private static Dictionary<string, HouseWindows> Load()
    {
        using Stream stream = typeof(HouseWindows).Assembly.GetManifestResourceStream("ForgeLine.SettlementWindows") ??
            throw new InvalidOperationException("The windows of the settlement models are missing.");
        using JsonDocument document = JsonDocument.Parse(stream);
        var models = new Dictionary<string, HouseWindows>(StringComparer.Ordinal);
        foreach (JsonProperty model in document.RootElement.EnumerateObject())
        {
            var windows = new List<HouseWindow>();
            foreach (JsonElement row in model.Value.GetProperty("walls").EnumerateArray())
            {
                float wall = Metres(row.GetProperty("wall"));
                // A wall that looks into another part of the house shows nobody.
                if (wall <= 0) continue;
                JsonElement side = row.GetProperty("out");
                var ahead = new Vector2(side[0].GetInt32(), side[1].GetInt32());
                foreach (JsonElement sill in row.GetProperty("sills").EnumerateArray())
                    foreach (JsonElement place in row.GetProperty("places").EnumerateArray())
                    {
                        Vector2 at = ahead * wall + (ahead.X == 0 ? new Vector2(Metres(place), 0) : new Vector2(0, Metres(place)));
                        windows.Add(new(new(at.X, Metres(sill), at.Y), ahead));
                    }
            }
            models.Add(model.Name, new()
            {
                Windows = [.. windows],
                Roof = model.Value.TryGetProperty("roof", out JsonElement roof)
                    ? (new(Metres(roof[0]), Metres(roof[1])), new(Metres(roof[2]), Metres(roof[3])), Metres(roof[4])) : null
            });
        }
        return models;
    }

    private static float Metres(JsonElement centimetres) => centimetres.GetInt32() * .01f;
}
