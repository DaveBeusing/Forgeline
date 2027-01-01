using System.Security.Cryptography;

namespace ForgeLine.Game;

// Registrations are application-owned data. Files cannot name types or introduce executable rules.
public sealed class ScenarioRegistry
{
    public const string SplitBasinMapSha256 = "399b9805f330b1007788a7474fa4c4cbf8c2f97af91116f11b4521648363700b";
    public const string CentralDivideMapSha256 = "4e997db37a83d26d6c5fedef39195fc3332ee007e08408414a22c17a9aab8418";
    public const string CentralDivideContentSha256 = "8ce5d84f79eed976df528299adce6c39e1386a2700309aa894c8db9ae147a9b1";
    public const string CentralDivideMapPath = "central-divide.flmap.json";
    public const string SettledCentralDivideMapSha256 = "0cf0618e8ef300626d6f39a785768c8c0cdc61aa8052ffe7722580916515467a";
    public const string SettledSplitBasinMapSha256 = "acce1f22563c3b7605861a43ed53c851069c98a335bc91982cbcbe3189ba1d03";
    public const string ComposedCentralDivideMapSha256 = "af864b24a65e744a8f9b69b0784d2c04476deadee85b3f72e0d589cc7e996dcd";
    public const string ComposedSplitBasinMapSha256 = "040bc21d550fd87ad9f2e025344b8f07f3f39c8b3a2f667cd29f7d692b8b2721";
    private readonly string _contentRoot;
    private readonly ScenarioDescriptor[] _descriptors;

    public static ScenarioRegistry Default => new(Path.Combine(AppContext.BaseDirectory, "maps"),
        [CentralDivideDescriptor, SplitBasinDescriptor, .. PracticeLessons.All.Select(PracticeLessons.Descriptor), SettledCentralDivideDescriptor, SettledSplitBasinDescriptor,
            ComposedCentralDivideDescriptor, ComposedSplitBasinDescriptor, .. RealPlaces.Descriptors]);

    public static ScenarioDescriptor CentralDivideDescriptor => new(
        CentralDivideScenario.CompositionKey, "Central Divide", CentralDivideMapPath,
        new("prototype.vertical_slice", 2, CentralDivideMapSha256, BattlefieldTerrainRecipe.CurrentVersion,
            ScenarioContentIdentity.DirectorateKey, CentralDivideContentSha256,
            ScenarioContentIdentity.StartRule, ScenarioContentIdentity.ObjectiveRule))
        { Description = "3.072 KM - RIDGE / TWO CROSSINGS" };

    public static ScenarioDescriptor SplitBasinDescriptor => new(
        SplitBasinBattlefield.CompositionKey, "Split Basin", "split-basin.flmap.json",
        new(SplitBasinBattlefield.MapKey, 2, SplitBasinMapSha256, BattlefieldTerrainRecipe.CurrentVersion,
            ScenarioContentIdentity.DirectorateKey, CentralDivideContentSha256,
            ScenarioContentIdentity.StartRule, ScenarioContentIdentity.ObjectiveRule))
        { Description = "2.048 KM - OPEN BASIN / OUTER ROUTE" };

    public static ScenarioDescriptor SettledCentralDivideDescriptor => CentralDivideDescriptor with
    {
        Key = SettledBattlefields.CentralDivideKey, MapPath = "central-divide-settled.flmap.json",
        Identity = CentralDivideDescriptor.Identity with { MapRevision = SettledBattlefields.MapRevision, MapSha256 = SettledCentralDivideMapSha256 },
        Description = "3.072 KM - TOWNS / TWO CROSSINGS"
    };

    public static ScenarioDescriptor SettledSplitBasinDescriptor => SplitBasinDescriptor with
    {
        Key = SettledBattlefields.SplitBasinKey, MapPath = "split-basin-settled.flmap.json",
        Identity = SplitBasinDescriptor.Identity with { MapRevision = SettledBattlefields.MapRevision, MapSha256 = SettledSplitBasinMapSha256 },
        Description = "2.048 KM - VILLAGES / OUTER ROUTE"
    };

    public static ScenarioDescriptor ComposedCentralDivideDescriptor => SettledCentralDivideDescriptor with
    {
        Key = SettledBattlefields.ComposedCentralDivideKey, MapPath = "central-divide-composed.flmap.json",
        Identity = SettledCentralDivideDescriptor.Identity with { MapRevision = SettledBattlefields.ComposedMapRevision, MapSha256 = ComposedCentralDivideMapSha256 }
    };

    public static ScenarioDescriptor ComposedSplitBasinDescriptor => SettledSplitBasinDescriptor with
    {
        Key = SettledBattlefields.ComposedSplitBasinKey, MapPath = "split-basin-composed.flmap.json",
        Identity = SettledSplitBasinDescriptor.Identity with { MapRevision = SettledBattlefields.ComposedMapRevision, MapSha256 = ComposedSplitBasinMapSha256 }
    };

    public ScenarioRegistry(string contentRoot, IReadOnlyList<ScenarioDescriptor> descriptors)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentRoot);
        ArgumentNullException.ThrowIfNull(descriptors);
        if (descriptors.Count is < 1 or > 64 || descriptors.Any(d => d is null || string.IsNullOrWhiteSpace(d.Key)) ||
            descriptors.Select(d => d.Key).Distinct(StringComparer.Ordinal).Count() != descriptors.Count)
            throw new ArgumentException("Scenario registrations must have unique keys and a bounded count.", nameof(descriptors));
        _contentRoot = Path.GetFullPath(contentRoot);
        _descriptors = descriptors.ToArray();
        foreach (var descriptor in _descriptors) ResolvePath(descriptor.MapPath);
    }

    public IReadOnlyList<ScenarioDescriptor> Descriptors => Array.AsReadOnly(_descriptors);

    public IReadOnlyList<ScenarioAvailability> Inspect() => _descriptors.Select(descriptor =>
    {
        try
        {
            if (descriptor.Place is { } place) { if (Check(place) is { } damage) return new(descriptor, false, damage); }
            else Resolve(descriptor.Key);
            return new ScenarioAvailability(descriptor, true, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException)
        { return new ScenarioAvailability(descriptor, false, error.Message); }
    }).ToArray();

    /// <summary>What is wrong with the file of a real place, or null. Building the whole city for that would hold up the menu.</summary>
    public string? Check(RealPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);
        try
        {
            var file = new FileInfo(ResolvePath(place.Id + PlacePackage.Extension));
            var state = (file.FullName, file.Exists ? file.Length : -1, file.Exists ? file.LastWriteTimeUtc : default, place.Sha256);
            if (s_checked.ContainsKey(state)) return null;
            PlacePackage.Verify(ReadBounded(file.FullName, PlacePackage.MaximumFileBytes), place.Sha256);
            s_checked[state] = true;
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or InvalidDataException) { return error.Message; }
    }

    /// <summary>Files that were right once. The menu asks every time it opens.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Path, long Length, DateTime Written, string Sha256), bool> s_checked = new();

    public MatchComposition Resolve(string key)
    {
        var descriptor = _descriptors.SingleOrDefault(d => string.Equals(d.Key, key, StringComparison.Ordinal)) ??
            throw new InvalidOperationException($"Unknown scenario '{key}'.");
        if (PracticeLessons.TryGet(key, out var practice))
        {
            var expected = PracticeLessons.Descriptor(practice!);
            if (descriptor.Identity != expected.Identity || descriptor.MapPath != expected.MapPath)
                throw new InvalidOperationException($"Practice scenario '{key}' has an incompatible registration.");
            return PracticeLessons.Compose(Resolve(CentralDivideScenario.CompositionKey), practice!);
        }
        if (descriptor.Place is not null) return ResolvePlace(descriptor);
        var identity = descriptor.Identity;
        string path = ResolvePath(descriptor.MapPath);
        string integrityPath = ResolvePath(descriptor.MapPath + ".sha256");
        byte[] payload = ReadBounded(path, BattlefieldMapArtifact.MaximumInputBytes);
        string digest = Convert.ToHexStringLower(SHA256.HashData(payload));
        string sidecar = System.Text.Encoding.ASCII.GetString(ReadBounded(integrityPath, 128)).Trim();
        if (!string.Equals(digest, identity.MapSha256, StringComparison.Ordinal) || sidecar != digest)
            throw new InvalidOperationException($"Scenario '{key}' map integrity does not match its registered revision.");
        var artifact = BattlefieldMapArtifact.Deserialize(payload);
        var content = CentralDivideScenario.CreateContent();
        if (artifact.Metadata.Key != identity.MapKey || artifact.MapRevision != identity.MapRevision ||
            artifact.Terrain.Version != identity.TerrainVersion || artifact.ContentKey != identity.ContentKey ||
            artifact.ContentSha256 != identity.ContentSha256 || artifact.StartRule != identity.StartRule ||
            artifact.ObjectiveRule != identity.ObjectiveRule || identity.ContentSha256 != ScenarioContentIdentity.ComputeSha256(content))
            throw new InvalidOperationException($"Scenario '{key}' terrain, content or rules are incompatible with this runtime.");
        foreach (var deposit in artifact.Resources)
            if (!content.Resources.TryGet(deposit.ResourceId, out _))
                throw new InvalidOperationException($"Scenario '{key}' references an unknown resource.");
        var battlefield = artifact.ToDefinition();
        var terrain = artifact.Terrain.Copy();
        return new MatchComposition(key, battlefield, content,
            map => BattlefieldTerrainFactory.Create(map, terrain),
            static (entities, inventories, factory, world, start, catalogs, stock) =>
                CentralDivideStartingBaseFactory.Create(entities, inventories, factory, world, start, stock, catalogs.Units, catalogs.Buildings),
            static systems => systems) { Identity = identity };
    }

    private MatchComposition ResolvePlace(ScenarioDescriptor descriptor)
    {
        ScenarioIdentity identity = descriptor.Identity;
        PlacePackage package = PlacePackage.FromFile(ReadBounded(ResolvePath(descriptor.MapPath), PlacePackage.MaximumFileBytes), identity.MapSha256);
        MatchContent content = CentralDivideScenario.CreateContent();
        if (package.Map.Metadata.Key != identity.MapKey || identity.ContentSha256 != ScenarioContentIdentity.ComputeSha256(content))
            throw new InvalidOperationException($"Scenario '{descriptor.Key}' does not fit this version of the game.");
        return new(descriptor.Key, PlacePackage.InClimate(package.Map, descriptor.BiomeProfileId), content, _ => package.Ground.Terrain,
            static (entities, inventories, factory, world, start, catalogs, stock) =>
                CentralDivideStartingBaseFactory.Create(entities, inventories, factory, world, start, stock, catalogs.Units, catalogs.Buildings),
            static systems => systems) { Identity = identity, Place = package.Ground, NavigationCellMeters = PlaceBuildings.NavigationCellMeters };
    }

    private string ResolvePath(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
            throw new ArgumentException("Scenario paths must be relative to the content root.");
        string path = Path.GetFullPath(Path.Combine(_contentRoot, relative));
        if (!path.StartsWith(_contentRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Scenario path escapes the content root.");
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Scenario paths cannot traverse symbolic links or reparse points.");
            if (string.Equals(current, _contentRoot, StringComparison.OrdinalIgnoreCase)) break;
        }
        return path;
    }

    private static byte[] ReadBounded(string path, int limit)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < 1 || stream.Length > limit) throw new IOException("Scenario file exceeds its input budget.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new IOException("Scenario file changed while reading.");
        return bytes;
    }
}
