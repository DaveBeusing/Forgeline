using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace ForgeLine.World;

/// <summary>A road, a railway or a watercourse of a real place. Points are x, z, x, z in decimeters from the upper left corner of the map.</summary>
/// <param name="WidthDecimeters">Zero if the data names no width.</param>
/// <param name="Level">Zero on the ground, above zero on bridges and ramps, below zero in a cutting.</param>
public sealed record PlaceLine(string Class, int[] Points, int WidthDecimeters, int Level, bool Bridge);

/// <summary>An area of a real place with its holes, in the units of <see cref="PlaceLine"/>.</summary>
public sealed record PlaceArea(string Class, int[] Outline, int[][] Holes);

/// <summary>The outline of a real building, in the units of <see cref="PlaceLine"/>.</summary>
/// <param name="Use">What the data says about its use. Empty for about half of all buildings.</param>
/// <param name="Floors">Zero if the data does not know.</param>
/// <param name="HeightDecimeters">Zero if the data does not know.</param>
public sealed record PlaceBuilding(string Use, int Floors, int HeightDecimeters, int[] Outline, int[][] Holes);

/// <summary>The part of a place source that shapes the ground. The files come from <c>build/places</c>, see docs/RealPlaces.md.</summary>
public sealed class PlaceSource
{
    public const int SpacingMeters = 4;
    private const int MaximumFileBytes = 64 * 1024 * 1024;

    private readonly ushort[] _heights;

    private PlaceSource(string id, string identity, int edgeMeters, int marginMeters, int baseCentimeters, int heightPercent, bool railwayBridges, ushort[] heights,
        PlaceLine[] roads, PlaceLine[] rails, PlaceLine[] watercourses, PlaceArea[] waters, PlaceBuilding[] buildings)
    {
        (Id, Identity, EdgeMeters, MarginMeters, BaseCentimeters, HeightPercent, RailwayBridgesCarryVehicles, _heights) =
            (id, identity, edgeMeters, marginMeters, baseCentimeters, heightPercent, railwayBridges, heights);
        (Roads, Rails, Watercourses, Waters, Buildings) = (roads, rails, watercourses, waters, buildings);
    }

    public string Id { get; }

    /// <summary>SHA-256 of <c>place.json</c>, which names the SHA-256 of all other files.</summary>
    public string Identity { get; }

    public int EdgeMeters { get; }
    public int MarginMeters { get; }
    public int BaseCentimeters { get; }

    /// <summary>How high the place shall look in the game, in percent of the real heights.</summary>
    public int HeightPercent { get; }

    /// <summary>Whether vehicles may use the railway bridges over wide water.</summary>
    public bool RailwayBridgesCarryVehicles { get; }

    /// <summary>Samples in a row, with the margin on both sides.</summary>
    public int SamplesPerSide => (EdgeMeters + 2 * MarginMeters) / SpacingMeters + 1;

    public IReadOnlyList<PlaceLine> Roads { get; }
    public IReadOnlyList<PlaceLine> Rails { get; }
    public IReadOnlyList<PlaceLine> Watercourses { get; }
    public IReadOnlyList<PlaceArea> Waters { get; }
    public IReadOnlyList<PlaceBuilding> Buildings { get; }

    /// <summary>The height of the survey at a sample. Column and row count from the corner of the margin.</summary>
    public int HeightMillimeters(int column, int row) => (BaseCentimeters + _heights[row * SamplesPerSide + column]) * 10;

    public static PlaceSource Load(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        byte[] manifest = Read(Path.Combine(folder, "place.json"));
        using JsonDocument document = JsonDocument.Parse(manifest);
        JsonElement place = document.RootElement, heights = place.GetProperty("heights"), files = place.GetProperty("files");
        int edge = place.GetProperty("edgeMeters").GetInt32(), margin = place.GetProperty("marginMeters").GetInt32();
        if (place.GetProperty("schemaVersion").GetInt32() != 1) throw new InvalidDataException("Unknown version of the place source.");
        if (edge is < 256 or > 8192 || margin is < 0 or > 2048 || edge % 256 != 0 || margin % 256 != 0 ||
            heights.GetProperty("spacingMeters").GetInt32() != SpacingMeters || heights.GetProperty("firstSampleMeters").GetInt32() != -margin)
            throw new InvalidDataException("The place source does not fit the lattice of the terrain.");

        int side = (edge + 2 * margin) / SpacingMeters + 1;
        byte[] raw = Checked("heights.bin");
        if (raw.Length != side * side * 2) throw new InvalidDataException("The heights of the place source are incomplete.");
        var samples = new ushort[side * side];
        for (int index = 0; index < samples.Length; index++) samples[index] = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(index * 2));

        using JsonDocument water = JsonDocument.Parse(Checked("water.json"));
        JsonElement[] waters = [.. water.RootElement.EnumerateArray()];
        using JsonDocument buildings = JsonDocument.Parse(Checked("buildings.json"));
        return new(place.GetProperty("id").GetString()!, Convert.ToHexStringLower(SHA256.HashData(manifest)), edge, margin, heights.GetProperty("baseCentimeters").GetInt32(), heights.GetProperty("percent").GetInt32(),
            place.GetProperty("railwayBridgesCarryVehicles").GetBoolean(), samples,
            Lines("roads.json"), Lines("rails.json"), [.. waters.Where(static item => item.TryGetProperty("line", out _)).Select(Line)],
            [.. waters.Where(static item => item.TryGetProperty("outline", out _)).Select(static item => new PlaceArea(Class(item), Points(item.GetProperty("outline")), Holes(item)))],
            [.. buildings.RootElement.EnumerateArray().Select(static item => new PlaceBuilding(item.TryGetProperty("use", out JsonElement use) ? use.GetString() ?? "" : "",
                item.TryGetProperty("floors", out JsonElement floors) ? floors.GetInt32() : 0,
                item.TryGetProperty("heightMeters", out JsonElement height) ? (int)(height.GetDecimal() * 10) : 0, Points(item.GetProperty("outline")), Holes(item)))]);

        byte[] Checked(string name)
        {
            byte[] content = Read(Path.Combine(folder, name));
            if (Convert.ToHexStringLower(SHA256.HashData(content)) != files.GetProperty(name).GetProperty("sha256").GetString())
                throw new InvalidDataException($"{name} does not belong to this place source.");
            return content;
        }

        PlaceLine[] Lines(string name)
        {
            using JsonDocument lines = JsonDocument.Parse(Checked(name));
            return [.. lines.RootElement.EnumerateArray().Select(Line)];
        }
    }

    private static PlaceLine Line(JsonElement item) => new(Class(item), Points(item.GetProperty("line")),
        item.TryGetProperty("widthMeters", out JsonElement width) ? (int)(width.GetDecimal() * 10) : 0,
        item.TryGetProperty("level", out JsonElement level) ? level.GetInt32() : 0,
        item.TryGetProperty("bridge", out JsonElement bridge) && bridge.GetBoolean());

    private static int[][] Holes(JsonElement item) => item.TryGetProperty("holes", out JsonElement holes) ? [.. holes.EnumerateArray().Select(Points)] : [];

    private static string Class(JsonElement item) => item.GetProperty("class").GetString() ?? "";

    private static int[] Points(JsonElement list)
    {
        int[] points = [.. list.EnumerateArray().Select(static value => value.GetInt32())];
        return points.Length >= 4 && points.Length % 2 == 0 ? points : throw new InvalidDataException("A line of the place source has no points.");
    }

    private static byte[] Read(string path)
    {
        var file = new FileInfo(path);
        return file.Length <= MaximumFileBytes ? File.ReadAllBytes(path) : throw new InvalidDataException($"{file.Name} is too large.");
    }
}
