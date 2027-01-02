using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using ForgeLine.World;

namespace ForgeLine.Game;

public sealed record GeneratedMapBlob(int Bytes, string Sha256);
public sealed record GeneratedMapManifest(int FormatVersion, GeneratedMapRecipe Recipe,
    string AssetSha256, string ContentSha256, string GameplaySha256, string VisualSha256,
    string BiomeSha256, string DecorationSha256, long DecorationInstances,
    GeneratedMapBlob Geography, GeneratedMapBlob Terrain);

/// <summary>Offline compilation. No registration, renderer or filesystem is required.</summary>
public static class GeneratedMapCompiler
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        IncludeFields = true, MaxDepth = 24,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static GeneratedMapPackage Compile(GeneratedMapRecipe recipe, string assetSha256,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        recipe.Validate();
        RequireHash(assetSha256, "asset identity");
        cancellationToken.ThrowIfCancellationRequested();
        var output = ProceduralTerrainFactory.Create(recipe.Terrain);
        var terrain = output.Terrain;
        var grid = recipe.Terrain.Generation;
        var result = ProceduralStrategicLayoutGenerator.Generate(terrain, grid, cancellationToken: cancellationToken);
        if (result.Layout is not { } layout)
            throw new InvalidDataException("Generated map qualification failed: " + string.Join("; ", result.Attempts.Select(a => a.Code + ": " + a.Message)));
        // Rivers cut valleys into the ground.
        terrain = layout.Terrain;
        var biomes = new BiomeField(grid, terrain);
        var chunks = terrain.Chunks;
        string biomeSha = HashAll(ChunkWork.Run(chunks.Count,
            index => BiomeFieldRaster.Create(biomes, chunks[index].Coordinate).ComputeFingerprint().Sha256, cancellationToken));
        var (map, qualified) = Settle(WithTacticalAreas(layout.Definition, recipe.BiomeProfileId), terrain, recipe, cancellationToken);

        byte[] geographyBytes = Serialize(new
        {
            FormatVersion = 1, map.Metadata, map.Starts, map.Resources, map.Sites,
            map.RoadNodes, map.RoadEdges, map.Crossings, map.Objectives,
            map.StaticNavigationObstacles, TacticalAreas = map.TacticalAreas.Areas
        });
        // Maps without a river keep the bytes and with them the identity that they always had.
        if (map.Rivers.Count > 0) geographyBytes = Serialize(new { FormatVersion = 2, Geography = JsonDocument.Parse(geographyBytes).RootElement, map.Rivers });
        if (map.Coast is not null) geographyBytes = Serialize(new { FormatVersion = 3, Geography = JsonDocument.Parse(geographyBytes).RootElement, map.Coast });
        if (geographyBytes.Length > BattlefieldMapArtifact.MaximumInputBytes)
            throw new InvalidDataException("Generated geography exceeds its budget.");
        byte[] terrainBytes = EncodeTerrain(terrain);
        var content = CentralDivideScenario.CreateContent();
        string contentSha = ScenarioContentIdentity.ComputeSha256(content);
        var geographyBlob = Blob(geographyBytes);
        var terrainBlob = Blob(terrainBytes);
        string gameplay = Hash(Serialize(new
        {
            recipe.GeneratorVersion, TerrainRecipe = recipe.Terrain, recipe.TacticalProfileId,
            ContentSha256 = contentSha, Geography = geographyBlob, Terrain = terrainBlob,
            LayoutSha256 = layout.Fingerprint.Sha256
        }));
        IScatterClearance clearance = new BattlefieldScatterClearance(map, layout.Reservations);
        if (recipe.SettlementProfileId is not null)
        {
            gameplay = Hash(Serialize(new { Base = gameplay, recipe.SettlementProfileId, SettlementSha256 = map.Settlement.Sha256 }));
            clearance = new SettlementScatterClearance(clearance, map.Settlement);
        }
        var scatter = new EnvironmentScatterGenerator(grid,
            EnvironmentScatterProfile.ForMap(recipe.ScatterProfileId, recipe.ScatterDensityPermille, recipe.MaximumScatterInstances), biomes, clearance);
        var decorations = ChunkWork.Run(chunks.Count, index =>
        {
            var decoration = scatter.GenerateChunk(chunks[index].Coordinate);
            return (decoration.Sha256, Instances: (long)decoration.Instances.Length);
        }, cancellationToken);
        long instances = decorations.Sum(d => d.Instances);
        string decorationSha = HashAll(decorations.Select(d => d.Sha256));
        string visual = Hash(Serialize(new
        {
            GameplaySha256 = gameplay, recipe.MaterialProfileId, recipe.ScatterProfileId,
            recipe.ScatterDensityPermille, recipe.MaximumScatterInstances,
            AssetSha256 = assetSha256, BiomeSha256 = biomeSha, DecorationSha256 = decorationSha
        }));
        if (recipe.BiomeProfileId is not null) visual = Hash(Serialize(new { Base = visual, recipe.BiomeProfileId }));
        var manifest = new GeneratedMapManifest(1, recipe, assetSha256, contentSha, gameplay, visual,
            biomeSha, decorationSha, instances, geographyBlob, terrainBlob);
        return new(manifest, map, terrain, biomes, clearance, geographyBytes, terrainBytes, qualified.Geography, qualified.Audit);
    }

    private sealed record Qualification(BattlefieldOperationalGeographyReport Geography, StrategicMapAuditReport Audit);

    // The complete gameplay geography passes the same gates after all generation stages.
    private static Qualification Qualify(BattlefieldDefinition map, TerrainWorld terrain, CancellationToken cancellationToken)
    {
        BattlefieldValidator.ValidateDefinition(map);
        var geography = BattlefieldOperationalGeographyValidator.Validate(map, terrain, minimumReliefMeters: ProceduralStrategicLayoutGenerator.MinimumReliefMeters);
        var audit = StrategicMapAudit.Analyze(map, terrain, cancellationToken: cancellationToken);
        if (ProceduralStrategicLayoutGenerator.FindUnaccepted(map, audit) is { } finding)
            throw new InvalidDataException("Generated map failed the complete strategic audit: " + finding.Id);
        if (ProceduralStrategicLayoutGenerator.FindRiverFault(map, terrain, audit) is { } fault)
            throw new InvalidDataException("Generated map failed the river audit: " + fault);
        if (ProceduralStrategicLayoutGenerator.FindCoastFault(map, terrain) is { } blocked)
            throw new InvalidDataException("Generated map failed the coast audit: " + blocked);
        return new(geography, audit);
    }

    private static (BattlefieldDefinition Map, Qualification Qualified) Settle(BattlefieldDefinition map, TerrainWorld terrain,
        GeneratedMapRecipe recipe, CancellationToken cancellationToken)
    {
        if (recipe.SettlementProfileId is not { } profile) return (map, Qualify(map, terrain, cancellationToken));
        for (int attempt = 0; ; attempt++)
        {
            var plan = SettlementGenerator.Generate(map, terrain, recipe.Terrain.Generation, profile, attempt, recipe.SettlementDensityPermille ?? 1000, recipe.CompositionProfileId, cancellationToken);
            var settled = SettlementGenerator.Apply(map, plan, map.MapRevision);
            try { return (settled, Qualify(settled, terrain, cancellationToken)); }
            // Buildings can make one side's routes much longer. Other places usually do not.
            catch (Exception error) when (attempt + 1 < SettlementGenerator.MaximumAttempts && error is InvalidDataException or InvalidOperationException) { }
        }
    }

    private static BattlefieldDefinition WithTacticalAreas(BattlefieldDefinition map, string? biome)
    {
        // Cover belongs to explicit site geography; decoration has no gameplay meaning.
        var areas = map.Sites.Select(site => new TacticalAreaDefinition("cover." + site.Key,
            site.DisplayName + " cover", new AxisAlignedBounds(
                new Vector3(site.BuildArea.Minimum.X, -128, site.BuildArea.Minimum.Z - 16),
                new Vector3(site.BuildArea.Maximum.X, 256, site.BuildArea.Minimum.Z - 4)), .75, false));
        return Copy(map, new TacticalAreaSet(areas), biome);
    }

    internal static BattlefieldDefinition Copy(BattlefieldDefinition map, TacticalAreaSet? areas = null, string? biome = null) => new(
        map.Metadata, map.Starts.ToArray(), map.Resources.ToArray(), [], map.Sites.ToArray(),
        map.RoadNodes.ToArray(), map.RoadEdges.ToArray(), map.Crossings.ToArray(), map.Objectives.ToArray(),
        map.StaticNavigationObstacles.ToArray(), map.TerrainVisual with
        { ProfileId = "terrain.biome.v1", BiomeProfileId = biome ?? map.TerrainVisual.BiomeProfileId, MaterialAssetIds = CentralDivideBattlefield.Create().TerrainVisual.MaterialAssetIds.ToArray() })
        { MapRevision = map.MapRevision, TacticalAreas = areas ?? map.TacticalAreas, Settlement = map.Settlement, Rivers = map.Rivers, Coast = map.Coast };

    private static byte[] EncodeTerrain(TerrainWorld terrain)
    {
        // Fixed little-endian IEEE samples retain the exact ITerrainQuery heights, including shared edges.
        var bytes = new byte[checked(8 + terrain.Chunks.Count * (8 + 65 * 65 * 4))];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 0x31544746); // FGT1
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), terrain.Chunks.Count);
        int offset = 8;
        foreach (var chunk in terrain.Chunks)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), chunk.Coordinate.X);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset + 4), chunk.Coordinate.Z);
            offset += 8;
            for (int z = 0; z < 65; z++) for (int x = 0; x < 65; x++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset), chunk.Heightfield.GetHeight(x, z));
                offset += 4;
            }
        }
        return bytes;
    }

    private static string HashAll(IEnumerable<string> hashes)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string item in hashes) hash.AppendData(Convert.FromHexString(item));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    internal static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
    internal static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    internal static GeneratedMapBlob Blob(byte[] bytes) => new(bytes.Length, Hash(bytes));
    internal static void RequireHash(string? value, string name)
    {
        if (value is not { Length: 64 } || value.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new InvalidDataException("Invalid SHA-256 " + name + ".");
    }
}
