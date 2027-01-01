using System.Buffers.Binary;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// The authored maps with villages, towns, factories, farms and fields. Authoring only: the finished places are stored in the
/// compiled maps, so a match never generates them again. The maps without settlements stay registered for saves and replays.
/// </summary>
public static class SettledBattlefields
{
    public const string CentralDivideKey = "central-divide.settled.v1";
    public const string SplitBasinKey = "split-basin.settled.v1";
    /// <summary>The same places with covered approaches, open ground, old positions and landmarks around them.</summary>
    public const string ComposedCentralDivideKey = "central-divide.settled.v2";
    public const string ComposedSplitBasinKey = "split-basin.settled.v2";
    /// <summary>The composed maps with amounts that fit their size and with resource fields.</summary>
    public const string FieldsCentralDivideKey = "central-divide.settled.v3";
    public const string FieldsSplitBasinKey = "split-basin.settled.v3";
    public const int MapRevision = 3, ComposedMapRevision = 4, FieldsMapRevision = 5;

    public static bool IsSettled(string compositionKey) => IsReplaced(compositionKey) || compositionKey is FieldsCentralDivideKey or FieldsSplitBasinKey;

    /// <summary>A newer map took the place of this one. It stays registered for saves and replays, but is no longer offered.</summary>
    public static bool IsReplaced(string compositionKey) => compositionKey is CentralDivideKey or SplitBasinKey or ComposedCentralDivideKey or ComposedSplitBasinKey;

    public static bool IsSplitBasin(string compositionKey) => compositionKey is SplitBasinKey or ComposedSplitBasinKey or FieldsSplitBasinKey;

    /// <summary>The composition key for a name on the command line, or null for an unknown name.</summary>
    public static string? ResolveAlias(string? name) => name switch
    {
        null => null,
        "central-divide" or CentralDivideScenario.CompositionKey => CentralDivideScenario.CompositionKey,
        "split-basin" or SplitBasinBattlefield.CompositionKey => SplitBasinBattlefield.CompositionKey,
        "central-divide-settled" or CentralDivideKey => CentralDivideKey,
        "split-basin-settled" or SplitBasinKey => SplitBasinKey,
        "central-divide-composed" or ComposedCentralDivideKey => ComposedCentralDivideKey,
        "split-basin-composed" or ComposedSplitBasinKey => ComposedSplitBasinKey,
        "central-divide-fields" or FieldsCentralDivideKey => FieldsCentralDivideKey,
        "split-basin-fields" or FieldsSplitBasinKey => FieldsSplitBasinKey,
        _ => PracticeLessons.TryGet(name, out _) ? name : null
    };

    public static BattlefieldDefinition Create(string compositionKey) => compositionKey switch
    {
        CentralDivideKey => Create(CentralDivideBattlefield.Create(), BattlefieldTerrainRecipe.CentralDivide(), CentralDivideSeed, SettlementGenerator.TownProfile),
        SplitBasinKey => Create(SplitBasinBattlefield.Create(), SplitBasinBattlefield.CreateTerrainRecipe(), SplitBasinSeed, SettlementGenerator.CountrysideProfile),
        ComposedCentralDivideKey => Create(CentralDivideBattlefield.Create(), BattlefieldTerrainRecipe.CentralDivide(), CentralDivideSeed, SettlementGenerator.TownProfile, MapCompositionProfiles.Strongholds),
        ComposedSplitBasinKey => Create(SplitBasinBattlefield.Create(), SplitBasinBattlefield.CreateTerrainRecipe(), SplitBasinSeed, SettlementGenerator.CountrysideProfile, MapCompositionProfiles.Strongholds),
        FieldsCentralDivideKey => Create(CentralDivideBattlefield.CreateWithFields(), BattlefieldTerrainRecipe.CentralDivide(), CentralDivideSeed, SettlementGenerator.TownProfile, MapCompositionProfiles.Strongholds, FieldsMapRevision),
        FieldsSplitBasinKey => Create(SplitBasinBattlefield.CreateWithFields(), SplitBasinBattlefield.CreateTerrainRecipe(), SplitBasinSeed, SettlementGenerator.CountrysideProfile, MapCompositionProfiles.Strongholds, FieldsMapRevision),
        _ => throw new ArgumentException("Unknown settled battlefield.", nameof(compositionKey))
    };

    // Reviewed plans: the strategic audit reports nothing that the map without settlements does not report as well.
    private const ulong CentralDivideSeed = 152, SplitBasinSeed = 109;

    internal static BattlefieldDefinition Create(BattlefieldDefinition map, BattlefieldTerrainRecipe recipe, ulong seed, string profile, string? composition = null, int? revision = null)
    {
        TerrainWorld terrain = BattlefieldTerrainFactory.Create(map, recipe);
        var generation = new WorldGenerationRecipe
        {
            Seed = seed,
            WidthInChunks = (int)(map.Metadata.WidthMeters / recipe.Grid.ChunkSizeMeters),
            HeightInChunks = (int)(map.Metadata.HeightMeters / recipe.Grid.ChunkSizeMeters)
        };
        return SettlementGenerator.Apply(map, SettlementGenerator.Generate(map, terrain, generation, profile, composition: composition), revision ?? (composition is null ? MapRevision : ComposedMapRevision));
    }
}

/// <summary>A settlement plan in a compiled map. Its obstacles are the last static navigation obstacles of the map.</summary>
public sealed record BattlefieldSettlement(int ObstacleCount, string[] Objects, SettlementStreet[] Streets,
    SettlementGround[] Grounds, SettlementPlace[] Places)
{
    private const int ObjectBytes = 19, ObjectsPerRow = 64;

    internal static BattlefieldSettlement? Capture(SettlementPlan plan)
    {
        if (plan.Objects.Count == 0) return null;
        var rows = plan.Objects.Chunk(ObjectsPerRow).Select(row =>
        {
            var bytes = new byte[row.Length * ObjectBytes];
            for (int i = 0; i < row.Length; i++)
            {
                Span<byte> target = bytes.AsSpan(i * ObjectBytes, ObjectBytes);
                BinaryPrimitives.WriteUInt16LittleEndian(target, row[i].Model);
                BinaryPrimitives.WriteInt32LittleEndian(target[2..], row[i].X);
                BinaryPrimitives.WriteInt32LittleEndian(target[6..], row[i].Y);
                BinaryPrimitives.WriteInt32LittleEndian(target[10..], row[i].Z);
                BinaryPrimitives.WriteUInt16LittleEndian(target[14..], row[i].YawCentidegrees);
                BinaryPrimitives.WriteUInt16LittleEndian(target[16..], row[i].ScalePermille);
                target[18] = row[i].Tint;
            }
            return Convert.ToBase64String(bytes);
        });
        return new(plan.Obstacles.Count, [.. rows], [.. plan.Streets], [.. plan.Grounds], [.. plan.Places]);
    }

    internal SettlementPlan ToPlan(AxisAlignedBounds[] mapObstacles) =>
        new(DecodeObjects(), [.. Streets], [.. Grounds], [.. Places], mapObstacles[^ObstacleCount..], null);

    internal void Validate(BattlefieldMapMetadata map, int mapObstacles)
    {
        static void Require(bool condition) { if (!condition) throw new InvalidOperationException("Compiled map contains invalid settlement data."); }
        Require(Objects is not null && Streets is not null && Grounds is not null && Places is not null &&
            ObstacleCount >= 0 && ObstacleCount <= Math.Min(mapObstacles, SettlementPlan.MaximumObstacles));
        Require(Objects!.Length is > 0 and <= SettlementPlan.MaximumObjects / ObjectsPerRow && Objects.All(row => row is not null) &&
            Streets!.Length <= 1024 && Grounds!.Length <= 4096 && Places!.Length <= 256);
        int width = (int)(map.WidthMeters * 1000), height = (int)(map.HeightMeters * 1000);
        bool Inside(int x, int z) => x >= 0 && z >= 0 && x < width && z < height;
        Require(DecodeObjects().All(o => o.Model < SettlementCatalog.Models.Count && Inside(o.X, o.Z) && Math.Abs((long)o.Y) <= 1_000_000 &&
            o.YawCentidegrees < 36000 && o.ScalePermille is >= 100 and <= 4000));
        Require(Streets!.All(s => Inside(s.StartX, s.StartZ) && Inside(s.EndX, s.EndZ) && (s.StartX, s.StartZ) != (s.EndX, s.EndZ) && s.Width is >= 1000 and <= 30_000));
        Require(Grounds!.All(g => Enum.IsDefined(g.Kind) && Inside(g.X, g.Z) && g.HalfWidth is > 0 and <= 1_000_000 &&
            g.HalfDepth is > 0 and <= 1_000_000 && g.YawCentidegrees < 36000));
        Require(Places!.All(p => Enum.IsDefined(p.Kind) && Inside(p.X, p.Z)));
    }

    private SettlementObject[] DecodeObjects()
    {
        var result = new List<SettlementObject>();
        foreach (string row in Objects)
        {
            byte[] bytes;
            try { bytes = Convert.FromBase64String(row); }
            catch (FormatException error) { throw new InvalidOperationException("Compiled map contains invalid settlement data.", error); }
            if (bytes.Length == 0 || bytes.Length % ObjectBytes != 0 || bytes.Length > ObjectsPerRow * ObjectBytes)
                throw new InvalidOperationException("Compiled map contains invalid settlement data.");
            for (int offset = 0; offset < bytes.Length; offset += ObjectBytes)
            {
                ReadOnlySpan<byte> source = bytes.AsSpan(offset, ObjectBytes);
                result.Add(new(BinaryPrimitives.ReadUInt16LittleEndian(source), BinaryPrimitives.ReadInt32LittleEndian(source[2..]),
                    BinaryPrimitives.ReadInt32LittleEndian(source[6..]), BinaryPrimitives.ReadInt32LittleEndian(source[10..]),
                    BinaryPrimitives.ReadUInt16LittleEndian(source[14..]), BinaryPrimitives.ReadUInt16LittleEndian(source[16..]), source[18]));
            }
        }
        return [.. result];
    }
}
