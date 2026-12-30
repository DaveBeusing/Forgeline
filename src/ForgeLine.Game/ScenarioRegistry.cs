using System.Security.Cryptography;

namespace ForgeLine.Game;

// Registrations are application-owned data. Files cannot name types or introduce executable rules.
public sealed class ScenarioRegistry
{
    public const string SplitBasinMapSha256 = "d9beac96884f68796bea59b98a9df63722a0f41bf46d4f03757e8e89373ffd14";
    public const string CentralDivideMapSha256 = "94b6a755c4c91924699c05d9ffca248a410712b3860da8b4b310e0896cbfb828";
    public const string CentralDivideContentSha256 = "71d1461b1b55c2043ed55d4ee7d79797646ebc2affc20fc34a16cb65a0a5f02f";
    public const string CentralDivideMapPath = "central-divide.flmap.json";
    public const string SettledCentralDivideMapSha256 = "b4929bc37e7e16b9a636e5013e7156f209cb7bae890b5451c1f62197906c1be7";
    public const string SettledSplitBasinMapSha256 = "5354b9ec57d54e4a2edfb0f6565d89c82722861c63d3490bf750513f9dfaae31";
    private readonly string _contentRoot;
    private readonly ScenarioDescriptor[] _descriptors;

    public static ScenarioRegistry Default => new(Path.Combine(AppContext.BaseDirectory, "maps"),
        [CentralDivideDescriptor, SplitBasinDescriptor, .. PracticeLessons.All.Select(PracticeLessons.Descriptor), SettledCentralDivideDescriptor, SettledSplitBasinDescriptor]);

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

    public ScenarioRegistry(string contentRoot, IReadOnlyList<ScenarioDescriptor> descriptors)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentRoot);
        ArgumentNullException.ThrowIfNull(descriptors);
        if (descriptors.Count is < 1 or > 16 || descriptors.Any(d => d is null || string.IsNullOrWhiteSpace(d.Key)) ||
            descriptors.Select(d => d.Key).Distinct(StringComparer.Ordinal).Count() != descriptors.Count)
            throw new ArgumentException("Scenario registrations must have unique keys and a bounded count.", nameof(descriptors));
        _contentRoot = Path.GetFullPath(contentRoot);
        _descriptors = descriptors.ToArray();
        foreach (var descriptor in _descriptors) ResolvePath(descriptor.MapPath);
    }

    public IReadOnlyList<ScenarioDescriptor> Descriptors => Array.AsReadOnly(_descriptors);

    public IReadOnlyList<ScenarioAvailability> Inspect() => _descriptors.Select(descriptor =>
    {
        try { Resolve(descriptor.Key); return new ScenarioAvailability(descriptor, true, null); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
        { return new ScenarioAvailability(descriptor, false, error.Message); }
    }).ToArray();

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
