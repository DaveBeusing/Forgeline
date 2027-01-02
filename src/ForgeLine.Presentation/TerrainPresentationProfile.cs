using System.Numerics;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public enum TerrainMaterialSlot : byte
{
    GrassGround = 0,
    Dirt = 1,
    Mud = 2,
    Rock = 3,
    Gravel = 4,
    IndustrialGround = 5,
    Concrete = 6,
    Scorched = 7
}

public readonly record struct TerrainMaterialDefinition(
    TerrainMaterialSlot Slot,
    string AssetId,
    Vector3 BaseColor,
    float Roughness,
    float Metallic,
    string? BaseColorTextureAssetId = null,
    TerrainSurfaceTexture? BaseColorTexture = null,
    float TextureTileMeters = 128.0f)
{
    /// <summary>The color that a climate gives the material, from 0 to 1.</summary>
    public Vector3 Tint { get; init; } = Vector3.One;
    /// <summary>Optional surface authored by a biome without changing the existing terrain slot identities.</summary>
    public ImpactSurface? ImpactSurface { get; init; }
}

public readonly record struct TerrainBlendRegion(
    TerrainMaterialSlot Slot,
    Vector2 Center,
    Vector2 HalfExtents,
    float FeatherMeters,
    float RotationRadians = 0,
    float Strength = .92f);

public sealed class TerrainPresentationProfile
{
    public const int MaterialSlotCount = 8;

    private const float TextureInfluence = 0.72f;
    private const float SecondaryTextureInfluence = 0.18f;

    private readonly Dictionary<TerrainMaterialSlot, TerrainMaterialDefinition> _materials;
    private readonly TerrainBlendRegion[] _regions;
    private readonly TerrainBlendRegion[] _surfaceMarks = [];
    private readonly BiomeTerrainMaterialSource? _biome;

    internal TerrainFieldRows FieldRows { get; init; } = TerrainFieldRows.Empty;

    /// <summary>The climate of the map.</summary>
    public BiomeLook Biome { get; private init; } = BiomeLook.Temperate;

    /// <summary>The river of the map, if it has one.</summary>
    public MapWater? Water
    {
        get;
        private init
        {
            field = value;
            // The palette of a chunk has to know the sand and the rock of a coast.
            if (value?.Coast is not null) _biome?.Initialize(this);
        }
    }

    /// <summary>The survey of a real place. Its margin continues the ground beyond the border of the map.</summary>
    public PlaceTerrainOutput? Place { get; init; }

    /// <summary>The country beyond the border of the map.</summary>
    public LandscapeBelt? Surroundings { get; private init; }

    /// <summary>Set for the ground of that country itself.</summary>
    internal LandscapeBelt? Landscape { get; init; }

    public TerrainPresentationProfile(
        IEnumerable<TerrainMaterialDefinition> materials,
        IEnumerable<TerrainBlendRegion>? regions = null)
    {
        ArgumentNullException.ThrowIfNull(materials);

        TerrainMaterialDefinition[] definitions = materials.ToArray();
        foreach (TerrainMaterialDefinition material in definitions)
        {
            if (material.ImpactSurface is { } surface && !Enum.IsDefined(surface))
                throw new ArgumentException("Terrain impact surfaces must be known values.", nameof(materials));
            if (!Enum.IsDefined(material.Slot) || !AssetId.TryParse(material.AssetId, out _) ||
                !float.IsFinite(material.TextureTileMeters) || material.TextureTileMeters < 1 || material.TextureTileMeters > 512 ||
                !float.IsFinite(material.Roughness) || material.Roughness < 0 || material.Roughness > 1 ||
                !float.IsFinite(material.Metallic) || material.Metallic < 0 || material.Metallic > 1 ||
                !float.IsFinite(material.BaseColor.X) || !float.IsFinite(material.BaseColor.Y) || !float.IsFinite(material.BaseColor.Z) ||
                Vector3.Clamp(material.Tint, Vector3.Zero, Vector3.One) != material.Tint || material.BaseColor.X < 0 || material.BaseColor.Y < 0 || material.BaseColor.Z < 0)
                throw new ArgumentException("Terrain materials require valid IDs, slots, finite factors and a 1–512m tile.", nameof(materials));
        }

        _materials =
            definitions.ToDictionary(
                static material => material.Slot);
        _regions =
            regions?.ToArray() ??
            [];
        foreach (TerrainBlendRegion region in _regions)
            if (!Enum.IsDefined(region.Slot) || !float.IsFinite(region.Center.X) || !float.IsFinite(region.Center.Y) ||
                !float.IsFinite(region.HalfExtents.X) || !float.IsFinite(region.HalfExtents.Y) ||
                region.HalfExtents.X <= 0 || region.HalfExtents.Y <= 0 || !float.IsFinite(region.FeatherMeters) || region.FeatherMeters < 0 ||
                !float.IsFinite(region.RotationRadians) || !float.IsFinite(region.Strength) || region.Strength < 0 || region.Strength > 1)
                throw new ArgumentException("Terrain regions require finite centers, positive extents and non-negative feathering.", nameof(regions));

        FallbackMaterial =
            _materials.TryGetValue(
                TerrainMaterialSlot.Dirt,
                out TerrainMaterialDefinition dirt)
                ? dirt
                : new TerrainMaterialDefinition(
                    TerrainMaterialSlot.Dirt,
                    "material.world.terrain.dirt",
                    new Vector3(0.34f, 0.28f, 0.20f),
                    0.88f,
                    0.0f);
    }

    public TerrainMaterialDefinition FallbackMaterial { get; }

    internal TerrainPresentationProfile(IEnumerable<TerrainMaterialDefinition> materials,
        IEnumerable<TerrainBlendRegion> regions, TerrainBlendRegion[] surfaceMarks, BiomeTerrainMaterialSource? biome = null) : this(materials, regions)
    {
        _surfaceMarks = surfaceMarks;
        _biome = biome?.Copy();
        _biome?.Initialize(this);
    }

    internal TerrainChunkSplatData? BuildBiomeSplat(TerrainChunk chunk) => _biome?.Build(chunk);
    public TerrainBiomePaletteDiagnostics? CaptureBiomePalette(ChunkCoordinate coordinate) => _biome?.Diagnostics(coordinate);

    public int SurfaceMarkCount => _surfaceMarks.Length;

    internal uint SurfaceMarkPriority(AxisAlignedBounds bounds)
    {
        uint mask = _biome?.InfrastructurePriority(bounds) ?? 0;
        foreach (var region in _surfaceMarks)
        {
            if (region.Strength == 0) continue;
            float cosine = MathF.Abs(MathF.Cos(region.RotationRadians)), sine = MathF.Abs(MathF.Sin(region.RotationRadians));
            Vector2 extent = new(cosine * region.HalfExtents.X + sine * region.HalfExtents.Y + region.FeatherMeters,
                sine * region.HalfExtents.X + cosine * region.HalfExtents.Y + region.FeatherMeters);
            if (region.Center.X + extent.X >= bounds.Minimum.X && region.Center.X - extent.X <= bounds.Maximum.X &&
                region.Center.Y + extent.Y >= bounds.Minimum.Z && region.Center.Y - extent.Y <= bounds.Maximum.Z)
                mask |= 1u << (int)region.Slot;
        }
        return mask;
    }

    public TerrainPresentationProfile WithSurfaceMarks(ITerrainSurfaceMarkSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ReadOnlySpan<TerrainSurfaceMark> marks = source.Marks.Span;
        if (_surfaceMarks.Length + marks.Length > TerrainSurfaceMarks.MaximumMarks) throw new ArgumentOutOfRangeException(nameof(source));
        var regions = new TerrainBlendRegion[_regions.Length + marks.Length];
        var priority = new TerrainBlendRegion[_surfaceMarks.Length + marks.Length];
        _regions.CopyTo(regions, 0);
        _surfaceMarks.CopyTo(priority, 0);
        for (int index = 0; index < marks.Length; index++)
            regions[_regions.Length + index] = priority[_surfaceMarks.Length + index] = marks[index].ToBlendRegion();
        return new(_materials.Values, regions, priority, _biome) { FieldRows = FieldRows, Water = Water, Place = Place, Surroundings = Surroundings, Biome = Biome };
    }

    internal TerrainPresentationProfile WithRegions(IEnumerable<TerrainBlendRegion> regions) =>
        new(_materials.Values, [.. _regions, .. regions], _surfaceMarks, _biome) { FieldRows = FieldRows, Water = Water, Place = Place, Surroundings = Surroundings, Biome = Biome };

    /// <summary>The same materials with other places.</summary>
    internal TerrainPresentationProfile WithOnlyRegions(IEnumerable<TerrainBlendRegion> regions) => new(_materials.Values, regions) { Biome = Biome };

    /// <summary>Adds regions under the existing ones, so that they do not cover roads and paved yards.</summary>
    internal TerrainPresentationProfile WithRegionsBelow(IEnumerable<TerrainBlendRegion> regions) =>
        new(_materials.Values, [.. regions, .. _regions], _surfaceMarks, _biome) { FieldRows = FieldRows, Water = Water, Place = Place, Surroundings = Surroundings, Biome = Biome };

    /// <summary>The same ground in another climate. It has to come before the country around the map.</summary>
    public TerrainPresentationProfile WithBiome(BiomeLook biome, RuntimeAssetCatalog? assets = null)
    {
        ArgumentNullException.ThrowIfNull(biome);
        if (Surroundings is not null || Biome != BiomeLook.Temperate) throw new InvalidOperationException("The climate belongs to the plain ground of a map.");
        return biome == BiomeLook.Temperate ? this :
            new(biome.Dress([.. _materials.Values], assets), _regions, _surfaceMarks, _biome) { FieldRows = FieldRows, Water = Water, Place = Place, Biome = biome };
    }

    /// <summary>The same ground with furrows and stubble rows on the fields of the map.</summary>
    public TerrainPresentationProfile WithFields(SettlementPlan settlement) =>
        new(_materials.Values, _regions, _surfaceMarks, _biome) { FieldRows = new(SettlementFields.Create(settlement)), Water = Water, Place = Place, Surroundings = Surroundings, Biome = Biome };

    /// <summary>The same ground with the bed and the banks of a river.</summary>
    public TerrainPresentationProfile WithWater(MapWater? water) => water is null ? this :
        new(_materials.Values, [.. _regions, .. water.Surface], _surfaceMarks, _biome) { FieldRows = FieldRows, Water = water, Place = Place, Surroundings = Surroundings, Biome = Biome };

    /// <summary>The same ground with the survey of a real place, which the country around the map continues.</summary>
    public TerrainPresentationProfile WithPlace(PlaceTerrainOutput? place) =>
        new(_materials.Values, _regions, _surfaceMarks, _biome) { FieldRows = FieldRows, Water = Water, Place = place, Surroundings = Surroundings, Biome = Biome };

    /// <summary>The same ground with the country around the map.</summary>
    /// <param name="terrain">The ground of the simulation.</param>
    public TerrainPresentationProfile WithSurroundings(TerrainWorld terrain) =>
        new(_materials.Values, _regions, _surfaceMarks, _biome)
        { FieldRows = FieldRows, Water = Water, Place = Place, Surroundings = LandscapeBelt.Create(Water?.Ground ?? terrain, this), Biome = Biome };

    /// <summary>Trees around the map. Empty without a country around it.</summary>
    /// <param name="map">The ground of the simulation.</param>
    public IEnumerable<EnvironmentScatterChunk> CreateSurroundingPlants(TerrainWorld map, CancellationToken cancellationToken = default) =>
        Surroundings is null ? [] : LandscapeWoods.Create(Surroundings, map, cancellationToken);

    public TerrainMaterialDefinition GetMaterial(
        TerrainMaterialSlot slot) =>
        _materials.TryGetValue(
            slot,
            out TerrainMaterialDefinition material)
            ? material
            : FallbackMaterial;

    public void CalculateMaterialWeights(
        Vector3 position,
        Vector3 normal,
        Span<float> destination)
    {
        if (destination.Length < MaterialSlotCount)
        {
            throw new ArgumentException(
                $"Terrain material weights require at least {MaterialSlotCount} values.",
                nameof(destination));
        }

        Span<float> weights =
            destination[..MaterialSlotCount];
        weights.Clear();

        if (Landscape is not null)
        {
            Landscape.Weights(position, normal, weights);
            NormalizeWeights(weights);
            return;
        }

        if (_biome is not null) _biome.Calculate(position, weights);
        else
        {
        Vector3 normalized =
            normal.LengthSquared() > 0.0001f
                ? Vector3.Normalize(normal)
                : Vector3.UnitY;
        float slope =
            Math.Clamp(
                1.0f - normalized.Y,
                0.0f,
                1.0f);
        float elevation =
            Math.Clamp(
                (position.Y + 20.0f) / 80.0f,
                0.0f,
                1.0f);

        float dirtBlend =
            Math.Clamp(
                elevation * 0.45f +
                slope * 0.45f,
                0.0f,
                1.0f);
        weights[(int)TerrainMaterialSlot.GrassGround] =
            1.0f - dirtBlend;
        weights[(int)TerrainMaterialSlot.Dirt] =
            dirtBlend;

        float mudBlend =
            Math.Clamp(
                (0.28f - elevation) *
                1.4f,
                0.0f,
                0.55f);
        ScaleWeights(
            weights,
            1.0f - mudBlend);
        weights[(int)TerrainMaterialSlot.Mud] +=
            mudBlend;

        float rockBlend =
            Math.Clamp(
                slope *
                2.1f,
                0.0f,
                1.0f);
        ScaleWeights(
            weights,
            1.0f - rockBlend);
        weights[(int)TerrainMaterialSlot.Rock] +=
            rockBlend;

        }

        if (Place is not null) PlaceGroundCover.Blend(Place.LandUse, position.X, position.Z, Biome.Snow > 0, weights);
        if (Water?.Coast is { } coast) CoastGround.Blend(coast, position.X, position.Z, weights);

        Vector2 point =
            new(
                position.X,
                position.Z);

        for (int index = 0;
             index < _regions.Length;
             index++)
        {
            TerrainBlendRegion region =
                _regions[index];
            float weight =
                CalculateRegionWeight(
                    point,
                    region);

            if (weight <= 0.0f)
            {
                continue;
            }

            ScaleWeights(
                weights,
                1.0f - weight);
            weights[(int)region.Slot] +=
                weight;
        }

        NormalizeWeights(
            weights);
    }

    public IReadOnlyList<TerrainMaterialDefinition> Materials =>
        _materials
            .OrderBy(static pair => pair.Key)
            .Select(static pair => pair.Value)
            .ToArray();

    public Vector4 SampleBaseColor(
        Vector3 position,
        Vector3 normal)
    {
        if (_biome is not null || Place is not null)
        {
            Span<float> weights = stackalloc float[MaterialSlotCount];
            CalculateMaterialWeights(position, normal, weights);
            Vector3 proceduralColor = Vector3.Zero;
            for (int slot = 0; slot < MaterialSlotCount; slot++)
                proceduralColor += SampleMaterialColor(GetMaterial((TerrainMaterialSlot)slot), position) * weights[slot];
            return new(Vector3.Clamp(proceduralColor, Vector3.Zero, Vector3.One), 1);
        }

        Vector3 normalized =
            normal.LengthSquared() > 0.0001f
                ? Vector3.Normalize(normal)
                : Vector3.UnitY;
        float slope =
            Math.Clamp(
                1.0f - normalized.Y,
                0.0f,
                1.0f);
        float elevation =
            Math.Clamp(
                (position.Y + 20.0f) / 80.0f,
                0.0f,
                1.0f);

        Vector3 grass =
            SampleMaterialColor(
                GetMaterial(
                    TerrainMaterialSlot.GrassGround),
                position);
        Vector3 dirt =
            SampleMaterialColor(
                GetMaterial(
                    TerrainMaterialSlot.Dirt),
                position);
        Vector3 mud =
            SampleMaterialColor(
                GetMaterial(
                    TerrainMaterialSlot.Mud),
                position);
        Vector3 rock =
            SampleMaterialColor(
                GetMaterial(
                    TerrainMaterialSlot.Rock),
                position);

        Vector3 color =
            Vector3.Lerp(
                grass,
                dirt,
                Math.Clamp(
                    elevation * 0.45f +
                    slope * 0.45f,
                    0.0f,
                    1.0f));
        color =
            Vector3.Lerp(
                color,
                mud,
                Math.Clamp(
                    (0.28f - elevation) *
                    1.4f,
                    0.0f,
                    0.55f));
        color =
            Vector3.Lerp(
                color,
                rock,
                Math.Clamp(
                    slope *
                    2.1f,
                    0.0f,
                    1.0f));

        Vector2 point =
            new(
                position.X,
                position.Z);

        for (int index = 0;
             index < _regions.Length;
             index++)
        {
            TerrainBlendRegion region =
                _regions[index];
            float weight =
                CalculateRegionWeight(
                    point,
                    region);

            if (weight <= 0.0f)
            {
                continue;
            }

            color =
                Vector3.Lerp(
                    color,
                    SampleMaterialColor(
                        GetMaterial(
                            region.Slot),
                        position),
                    weight);
        }

        return new Vector4(
            Vector3.Clamp(
                color,
                Vector3.Zero,
                Vector3.One),
            1.0f);
    }

    public static TerrainPresentationProfile CreateCentralDivide(
        RuntimeAssetCatalog? runtimeAssets = null)
    {
        TerrainMaterialDefinition[] defaults =
        [
            new(
                TerrainMaterialSlot.GrassGround,
                "material.world.terrain.grass_ground",
                new Vector3(0.29f, 0.39f, 0.22f),
                0.90f,
                0.0f,
                TextureTileMeters: 32.0f),
            new(
                TerrainMaterialSlot.Dirt,
                "material.world.terrain.dirt",
                new Vector3(0.42f, 0.32f, 0.21f),
                0.92f,
                0.0f,
                TextureTileMeters: 32.0f),
            new(
                TerrainMaterialSlot.Mud,
                "material.world.terrain.mud",
                new Vector3(0.29f, 0.25f, 0.18f),
                0.98f,
                0.0f,
                TextureTileMeters: 24.0f),
            new(
                TerrainMaterialSlot.Rock,
                "material.world.terrain.rock",
                new Vector3(0.46f, 0.47f, 0.44f),
                0.82f,
                0.0f,
                TextureTileMeters: 32.0f),
            new(
                TerrainMaterialSlot.Gravel,
                "material.world.terrain.gravel",
                new Vector3(0.50f, 0.47f, 0.40f),
                0.88f,
                0.0f,
                TextureTileMeters: 24.0f),
            new(
                TerrainMaterialSlot.IndustrialGround,
                "material.world.terrain.industrial_ground",
                new Vector3(0.37f, 0.38f, 0.35f),
                0.78f,
                0.05f,
                TextureTileMeters: 32.0f),
            new(
                TerrainMaterialSlot.Concrete,
                "material.world.terrain.concrete",
                new Vector3(0.56f, 0.56f, 0.52f),
                0.84f,
                0.0f,
                TextureTileMeters: 24.0f),
            new(
                TerrainMaterialSlot.Scorched,
                "material.world.terrain.scorched",
                new Vector3(0.20f, 0.17f, 0.14f),
                0.96f,
                0.0f,
                TextureTileMeters: 32.0f)
        ];

        TerrainMaterialDefinition[] materials =
            defaults
                .Select(
                    material =>
                        ResolveRuntimeMaterial(
                            runtimeAssets,
                            material))
                .ToArray();

        return new TerrainPresentationProfile(
            materials,
            [
                new(TerrainMaterialSlot.Dirt, new(430, 720), new(110, 45), 100, .2f, .3f),
                new(TerrainMaterialSlot.Dirt, new(1050, 440), new(130, 60), 110, 1.1f, .24f),
                new(TerrainMaterialSlot.Dirt, new(2630, 2770), new(110, 45), 100, -.2f, .3f),
                new(TerrainMaterialSlot.Dirt, new(2040, 2680), new(130, 60), 110, -1.1f, .24f),
                new(TerrainMaterialSlot.Rock, new(1300, 580), new(90, 35), 80, -.5f, .28f),
                new(TerrainMaterialSlot.Rock, new(1820, 2630), new(90, 35), 80, .3f, .28f),
                .. CreateRoadRegions(),
                .. CreatePatch(TerrainMaterialSlot.IndustrialGround, new(650, 305), new(43, 27), 0),
                .. CreatePatch(TerrainMaterialSlot.IndustrialGround, new(2420, 2775), new(43, 27), 1),
                .. CreatePatch(TerrainMaterialSlot.IndustrialGround, new(460, 1220), new(43, 27), 2),
                .. CreatePatch(TerrainMaterialSlot.IndustrialGround, new(2610, 1220), new(43, 27), 3),
                new(
                    TerrainMaterialSlot.Concrete,
                    new Vector2(
                        1_536.0f,
                        920.0f),
                    new Vector2(
                        78.0f,
                        58.0f),
                    12.0f),
                .. CreateIndustrialGroundRegions(),
                .. CreatePatch(TerrainMaterialSlot.Scorched, new(1610, 1690), new(90, 80), 4)
            ]);
    }

    /// <summary>
    /// Ground without a border of its own. One rectangle shows from far away as a dark diamond in the grass, so smaller and paler
    /// pieces lie around its middle, each turned another way.
    /// </summary>
    private static IEnumerable<TerrainBlendRegion> CreatePatch(TerrainMaterialSlot slot, Vector2 center, Vector2 half, int turn)
    {
        float soft = MathF.Min(half.X, half.Y);
        for (int piece = 0; piece < 5; piece++)
        {
            (float sine, float cosine) = MathF.SinCos(turn * 1.3f + piece * 2.4f);
            Vector2 offset = new(cosine * half.X * (.6f + .07f * piece), sine * half.Y * (.6f + .07f * piece));
            yield return new(slot, center + offset, half * (.3f - .03f * piece), soft * (.95f - .08f * piece), turn + piece * .9f, .5f);
        }
        yield return new(slot, center, half * .45f, soft * 1.1f, turn * .7f + .3f);
    }

    private static IEnumerable<TerrainBlendRegion> CreateIndustrialGroundRegions()
    {
        // Compact working areas and soft offset fringes replace the isolated 300x240m rectangles.
        foreach (var (center, orientation) in new[]
        {
            (new Vector2(650, 520), 1f),
            (new Vector2(2420, 2560), -1f)
        })
        {
            yield return new(TerrainMaterialSlot.IndustrialGround, center, new(48, 34), 58, .12f * orientation);
            yield return new(TerrainMaterialSlot.IndustrialGround, center + new Vector2(72, 42) * orientation,
                new(22, 14), 30, -.24f * orientation, .32f);
            yield return new(TerrainMaterialSlot.IndustrialGround, center + new Vector2(-58, -42) * orientation,
                new(18, 12), 28, .35f * orientation, .34f);
        }
    }

    private static IEnumerable<TerrainBlendRegion> CreateRoadRegions()
    {
        BattlefieldDefinition map = CentralDivideBattlefield.Create();
        // Apply all shoulders before gravel so junction overlaps cannot muddy a road center.
        foreach (TerrainMaterialSlot slot in new[] { TerrainMaterialSlot.Mud, TerrainMaterialSlot.Gravel })
        foreach (BattlefieldRoadEdgeDefinition edge in map.RoadEdges)
        {
            Vector3 a = map.RoadNodes.First(x => x.Key == edge.SourceNodeKey).Position;
            Vector3 b = map.RoadNodes.First(x => x.Key == edge.DestinationNodeKey).Position;
            Vector2 delta = new(b.X - a.X, b.Z - a.Z);
            yield return new(slot, new((a.X + b.X) * .5f, (a.Z + b.Z) * .5f),
                new(delta.Length() * .5f, slot == TerrainMaterialSlot.Mud ? 14 : 8),
                slot == TerrainMaterialSlot.Mud ? 18 : 8, MathF.Atan2(delta.Y, delta.X));
        }
    }

    /// <summary>The material with this id, or the other one if the assets do not have it.</summary>
    internal static TerrainMaterialDefinition ResolveOwnMaterial(RuntimeAssetCatalog? assets, TerrainMaterialDefinition other, string id) =>
        assets?.TryGet(AssetId.Parse(id), out _) == true ? ResolveRuntimeMaterial(assets, other with { AssetId = id }) : other;

    private static TerrainMaterialDefinition ResolveRuntimeMaterial(
        RuntimeAssetCatalog? runtimeAssets,
        TerrainMaterialDefinition fallback)
    {
        if (runtimeAssets is null)
        {
            return fallback;
        }

        AssetId id =
            AssetId.Parse(
                fallback.AssetId);

        if (!runtimeAssets.TryGet(
                id,
                out RuntimeAssetRecord? record) ||
            record is null ||
            record.Type != RuntimeAssetType.Material)
        {
            return fallback;
        }

        try
        {
            RuntimeAssetContent content =
                runtimeAssets.Read(
                    id);
            using JsonDocument document =
                JsonDocument.Parse(
                    content.Payload);
            JsonElement root =
                document.RootElement;

            if (!TryReadBaseColor(
                    root,
                    out Vector3 baseColor) ||
                !TryReadUnitFactor(
                    root,
                    "roughnessFactor",
                    out float roughness) ||
                !TryReadUnitFactor(
                    root,
                    "metallicFactor",
                    out float metallic))
            {
                return fallback;
            }

            string? textureAssetId =
                TryReadTextureAssetId(
                    root,
                    "baseColorTexture");
            TerrainSurfaceTexture? texture =
                TryResolveTexture(
                    runtimeAssets,
                    textureAssetId);

            return fallback with
            {
                BaseColor = baseColor,
                Roughness = roughness,
                Metallic = metallic,
                BaseColorTextureAssetId =
                    texture is null
                        ? null
                        : textureAssetId,
                BaseColorTexture =
                    texture
            };
        }
        catch (IOException)
        {
            return fallback;
        }
        catch (InvalidDataException)
        {
            return fallback;
        }
        catch (JsonException)
        {
            return fallback;
        }
        catch (ArgumentException)
        {
            return fallback;
        }
        catch (OverflowException)
        {
            return fallback;
        }
    }

    private static TerrainSurfaceTexture? TryResolveTexture(
        RuntimeAssetCatalog runtimeAssets,
        string? textureAssetId)
    {
        if (string.IsNullOrWhiteSpace(
                textureAssetId) ||
            !AssetId.TryParse(
                textureAssetId,
                out AssetId id) ||
            !runtimeAssets.TryGet(
                id,
                out RuntimeAssetRecord? record) ||
            record is null ||
            record.Type != RuntimeAssetType.Texture)
        {
            return null;
        }

        RuntimeAssetContent content =
            runtimeAssets.Read(
                id);

        return TerrainSurfaceTexture.FromRuntimeAsset(
            content);
    }

    private static Vector3 SampleMaterialColor(
        in TerrainMaterialDefinition material,
        Vector3 position)
    {
        TerrainSurfaceTexture? texture =
            material.BaseColorTexture;

        if (texture is null)
        {
            return material.BaseColor * material.Tint;
        }

        Vector2 point =
            new(
                position.X,
                position.Z);
        Vector3 primary =
            texture.SampleWorld(
                point,
                material.TextureTileMeters);

        Vector2 secondaryPoint =
            new(
                point.X *
                    0.43f +
                material.TextureTileMeters *
                    0.37f,
                point.Y *
                    0.43f -
                material.TextureTileMeters *
                    0.29f);
        Vector3 secondary =
            texture.SampleWorld(
                secondaryPoint,
                material.TextureTileMeters *
                2.35f);
        Vector3 sampled =
            Vector3.Lerp(
                primary,
                secondary,
                SecondaryTextureInfluence);

        return material.Tint * Vector3.Lerp(
            material.BaseColor,
            sampled,
            TextureInfluence);
    }

    private static bool TryReadBaseColor(
        JsonElement root,
        out Vector3 baseColor)
    {
        baseColor = default;

        if (!root.TryGetProperty(
                "baseColorFactor",
                out JsonElement factor) ||
            factor.ValueKind !=
            JsonValueKind.Array ||
            factor.GetArrayLength() != 4)
        {
            return false;
        }

        JsonElement.ArrayEnumerator values =
            factor.EnumerateArray();
        Span<float> channels =
            stackalloc float[4];
        int index = 0;

        foreach (JsonElement value in values)
        {
            if (!value.TryGetSingle(
                    out float channel) ||
                !float.IsFinite(
                    channel) ||
                channel < 0.0f ||
                channel > 1.0f)
            {
                return false;
            }

            channels[index++] =
                channel;
        }

        baseColor =
            new Vector3(
                channels[0],
                channels[1],
                channels[2]);
        return true;
    }

    private static bool TryReadUnitFactor(
        JsonElement root,
        string propertyName,
        out float value)
    {
        value = default;

        return root.TryGetProperty(
                propertyName,
                out JsonElement element) &&
            element.TryGetSingle(
                out value) &&
            float.IsFinite(
                value) &&
            value >= 0.0f &&
            value <= 1.0f;
    }

    private static string? TryReadTextureAssetId(
        JsonElement root,
        string propertyName)
    {
        if (!root.TryGetProperty(
                propertyName,
                out JsonElement element) ||
            element.ValueKind !=
            JsonValueKind.String)
        {
            return null;
        }

        string? value =
            element.GetString();

        return string.IsNullOrWhiteSpace(
                value)
            ? null
            : value;
    }

    private static void ScaleWeights(
        Span<float> weights,
        float factor)
    {
        for (int index = 0;
             index < weights.Length;
             index++)
        {
            weights[index] *=
                factor;
        }
    }

    private static void NormalizeWeights(
        Span<float> weights)
    {
        float total = 0.0f;

        for (int index = 0;
             index < weights.Length;
             index++)
        {
            float value =
                float.IsFinite(weights[index])
                    ? MathF.Max(weights[index], 0.0f)
                    : 0.0f;
            weights[index] =
                value;
            total +=
                value;
        }

        if (total <= 1e-6f)
        {
            weights.Clear();
            weights[(int)TerrainMaterialSlot.Dirt] =
                1.0f;
            return;
        }

        float reciprocal =
            1.0f /
            total;

        for (int index = 0;
             index < weights.Length;
             index++)
        {
            weights[index] *=
                reciprocal;
        }
    }

    private static float CalculateRegionWeight(
        Vector2 point,
        in TerrainBlendRegion region)
    {
        Vector2 offset = point - region.Center;
        float cosine = MathF.Cos(region.RotationRadians);
        float sine = MathF.Sin(region.RotationRadians);
        Vector2 local = new(offset.X * cosine + offset.Y * sine, -offset.X * sine + offset.Y * cosine);
        Vector2 distance = Vector2.Abs(local) - region.HalfExtents;
        float dx =
            MathF.Max(
                distance.X,
                0.0f);
        float dz =
            MathF.Max(
                distance.Y,
                0.0f);
        float outside =
            MathF.Sqrt(
                dx *
                dx +
                dz *
                dz);

        if (outside <= 0.0f)
        {
            return region.Strength;
        }

        if (region.FeatherMeters <=
                0.0f ||
            outside >=
                region.FeatherMeters)
        {
            return 0.0f;
        }

        float t = 1.0f - outside / region.FeatherMeters;
        return region.Strength * t * t * (3.0f - 2.0f * t);
    }
}
