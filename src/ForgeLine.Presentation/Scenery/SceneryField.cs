using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// All scenery of a map in the form that the graphics card reads. The content depends only on the map and on the density of
/// the quality profile. Items that stand together follow each other, so that whole groups can be left out at once.
/// </summary>
internal sealed class SceneryField
{
    /// <summary>Few plants are left where they are small, and those are drawn larger by this factor at most.</summary>
    internal const float MostGrowth = 1.5f;

    internal SceneryItem[] Items { get; }
    internal SceneryCluster[] Clusters { get; }
    /// <summary>One item of every look with a scale of one, from which the renderer finds meshes and materials.</summary>
    internal RenderInstance[] Looks { get; }
    /// <summary>The looks of every chunk with their largest item, for the textures and meshes that have to be loaded.</summary>
    internal ChunkLook[] ChunkLooks { get; }
    /// <summary>Items without the empty places at the ends of the chunks.</summary>
    internal int Count { get; }
    internal ChunkDecorationSnapshot Source { get; }
    /// <summary>First of three damage looks, or -1. Original looks and item identities retain their ordering.</summary>
    internal int[] BuildingDamageLooks { get; }
    /// <summary>The look of the remains of a tree or a vehicle, or -1. The look after it is a fallen trunk.</summary>
    internal int[] RuinLooks { get; }
    internal IReadOnlyDictionary<int, int> BuildingPlaces { get; }
    internal int BuildingStageWordCount => Math.Max(1, (Source.Settlement.Objects.Count + 15) / 16);

    // Place of every item of the snapshot, or -1 if the density leaves it out.
    private readonly int[] _places;
    private readonly int[] _firstPlaces;

    internal readonly record struct ChunkLook(AxisAlignedBounds Bounds, int Look, float Scale);
    private readonly record struct LookKey(string Asset, ForestSeason Season, WorldVisualId Visual, WorldPresentationKind Kind, float Pivot, Vector3 Size, bool Crop, bool Settlement);

    internal int PlaceOf(int chunk, int item) => _places[_firstPlaces[chunk] + item];

    internal SceneryField(ChunkDecorationSnapshot source, in VegetationRenderSettings settings)
    {
        Source = source;
        _places = new int[source.InstanceCount];
        _firstPlaces = new int[source.Chunks.Length];
        var known = new Dictionary<LookKey, int>();
        var looks = new List<RenderInstance>();
        var items = new List<SceneryItem>(source.InstanceCount + source.Chunks.Length * SceneryCluster.Items / 2);
        var clusters = new List<SceneryCluster>();
        var chunkLooks = new List<ChunkLook>();
        var near = new Dictionary<(int Species, string? Asset), int>();
        var largest = new Dictionary<int, float>();
        var buildingPlaces = new Dictionary<int, int>();
        int first = 0;
        for (int number = 0; number < source.Chunks.Length; number++)
        {
            ChunkDecorationChunk chunk = source.Chunks[number];
            _firstPlaces[number] = first;
            near.Clear(); largest.Clear();
            int[] order = Order(chunk);
            Vector3 lowest = new(float.PositiveInfinity), highest = new(float.NegativeInfinity);
            foreach (int index in order)
            {
                ref readonly ScatterInstance item = ref chunk.Instances[index];
                double rank = VegetationRenderSettings.Rank(item.StableId);
                string? asset = ForestPalette.Replacement(chunk.Species[item.SpeciesIndex].AssetId, rank, out _);
                if (source.Season == ForestSeason.Dry) asset = ForestPalette.InDryLand(asset ?? chunk.Species[item.SpeciesIndex].AssetId, rank).AssetId;
                float scale = item.ScalePermille / 1000f;
                if (!near.TryGetValue((item.SpeciesIndex, asset), out int look)) near.Add((item.SpeciesIndex, asset), look = LookOf(chunk, item, source.Season));
                if (looks[look].WorldFeature.Kind == WorldPresentationKind.Vegetation && settings.Density < 1 && !(rank < settings.Density)) { _places[first + index] = -1; continue; }
                largest[look] = MathF.Max(largest.GetValueOrDefault(look), scale);
                ScatterTransform transform = chunk.Transform(item);
                _places[first + index] = items.Count;
                uint rankBits = (uint)(rank * 65536);
                SceneryMarks marks = item.Classification == ScatterClassification.Landmark ? SceneryMarks.Landmark : 0;
                if (SettlementDecoration.TryBuildingObjectIndex(source.Settlement, item.StableId, out int objectIndex))
                {
                    if (objectIndex >= ushort.MaxValue || item.Classification != ScatterClassification.Landmark)
                        throw new InvalidOperationException("Settlement building indices must fit the marked, unthinned scenery slot.");
                    buildingPlaces.Add(objectIndex, items.Count);
                    // Buildings are landmarks and never use the thinning rank. Reuse those bits, preserving the 24-byte layout.
                    rankBits = (uint)objectIndex + 1; marks |= SceneryMarks.SettlementBuilding;
                }
                items.Add(new(transform.PositionMeters, SceneryItem.PackTurn(transform.YawDegrees * MathF.PI / 180), item.ScalePermille | (uint)(look + 1) << 16,
                    rankBits | (uint)item.TintUnorm8 << 16 | (uint)marks << 24));
                // Encloses every turn, the wind and the growth, wherever the pivot lies.
                Vector3 size = looks[look].Transform.Scale * scale * MostGrowth;
                float reach = size.Length() * (1 + VegetationVisualMotion.MaximumAngle);
                lowest = Vector3.Min(lowest, transform.PositionMeters - new Vector3(reach));
                highest = Vector3.Max(highest, transform.PositionMeters + new Vector3(reach));
                Count++;
                if (items.Count % SceneryCluster.Items == 0) Close(SceneryCluster.Items);
            }
            int filled = items.Count % SceneryCluster.Items;
            if (filled > 0)
            {
                while (items.Count % SceneryCluster.Items != 0) items.Add(default);
                Close(filled);
            }
            foreach ((int look, float scale) in largest) chunkLooks.Add(new(chunk.Bounds, look, scale));
            first += chunk.Instances.Length;

            void Close(int count)
            {
                clusters.Add(new(lowest, (uint)count, highest, 0));
                lowest = new(float.PositiveInfinity); highest = new(float.NegativeInfinity);
            }
        }
        int originalLooks = looks.Count;
        var damageLooks = Enumerable.Repeat(-1, originalLooks).ToList();
        for (int index = 0; index < originalLooks; index++)
        {
            RenderInstance original = looks[index];
            if (!SettlementBuildingDamageCatalog.Contains(original.Decoration.MeshAssetId)) continue;
            if (looks.Count + 3 > ushort.MaxValue) throw new InvalidOperationException("The scenery has too many damage looks.");
            damageLooks[index] = looks.Count;
            foreach (SettlementBuildingStage stage in new[] { SettlementBuildingStage.Damaged, SettlementBuildingStage.Ruined, SettlementBuildingStage.Rubble })
            {
                float shade = stage == SettlementBuildingStage.Damaged ? .9f : stage == SettlementBuildingStage.Ruined ? .72f : .65f;
                looks.Add(original with { Decoration = original.Decoration with
                    { MeshAssetId = SettlementBuildingDamageCatalog.AssetFor(original.Decoration.MeshAssetId!, stage), Tint = shade } });
                damageLooks.Add(-1);
            }
        }
        // Remains are shared, because many kinds of trees leave the same ones.
        int withBuildings = looks.Count;
        var ruinLooks = Enumerable.Repeat(-1, withBuildings).ToList();
        var ruins = new Dictionary<(string Asset, ForestSeason Season, float Tint), int>();
        for (int index = 0; index < originalLooks; index++)
        {
            RenderInstance original = looks[index];
            if (!SceneryRuins.Has(original)) continue;
            RenderInstance rest = SceneryRuins.Replace(original, SceneryFate.Stump, 1), trunk = SceneryRuins.Replace(original, SceneryFate.Trunk, 1);
            var key = (rest.Decoration.MeshAssetId!, rest.Decoration.Season, rest.Decoration.Tint);
            if (!ruins.TryGetValue(key, out int ruin))
            {
                if (looks.Count + 2 > ushort.MaxValue) throw new InvalidOperationException("The scenery has too many looks of remains.");
                ruins.Add(key, ruin = looks.Count);
                looks.Add(rest); looks.Add(trunk);
                damageLooks.Add(-1); damageLooks.Add(-1); ruinLooks.Add(-1); ruinLooks.Add(-1);
            }
            ruinLooks[index] = ruin;
        }
        foreach (ChunkLook chunk in chunkLooks.ToArray())
            if (ruinLooks[chunk.Look] is >= 0 and var ruin)
                for (int part = 0; part < 2; part++) chunkLooks.Add(chunk with { Look = ruin + part });
        // Request the derived geometry through the same bounded material/mesh residency path as intact scenery.
        foreach (ChunkLook chunk in chunkLooks.ToArray())
            if (damageLooks[chunk.Look] is >= 0 and var firstDamage)
                for (int stage = 0; stage < 3; stage++) chunkLooks.Add(chunk with { Look = firstDamage + stage });
        Items = [.. items]; Clusters = [.. clusters]; Looks = [.. looks]; ChunkLooks = [.. chunkLooks];
        BuildingDamageLooks = [.. damageLooks]; RuinLooks = [.. ruinLooks]; BuildingPlaces = buildingPlaces;

        int LookOf(ChunkDecorationChunk chunk, in ScatterInstance item, ForestSeason season)
        {
            RenderInstance sample = ChunkDecorationResidency.Describe(chunk, item, 0, season);
            Vector3 size = sample.Transform.Scale / (item.ScalePermille / 1000f);
            // Rounded, because the same species at another size must not become another look.
            size = new(MathF.Round(size.X, 3), MathF.Round(size.Y, 3), MathF.Round(size.Z, 3));
            var key = new LookKey(sample.Decoration.MeshAssetId!, sample.Decoration.Season, sample.WorldFeature.Visual, sample.WorldFeature.Kind,
                sample.Decoration.PivotHeight, size, sample.Decoration.IsCrop, sample.Decoration.IsSettlement);
            if (known.TryGetValue(key, out int look)) return look;
            if (looks.Count == ushort.MaxValue) throw new InvalidOperationException("The scenery has too many different looks.");
            known.Add(key, look = looks.Count);
            looks.Add(sample with { Transform = new(Vector3.Zero, Quaternion.Identity, size), Decoration = sample.Decoration with { StableId = 0, Tint = 1, IsLandmark = false } });
            return look;
        }
    }

    // Follows a curve through the chunk on which neighbours stay together.
    private static int[] Order(ChunkDecorationChunk chunk)
    {
        var order = new int[chunk.Instances.Length];
        var keys = new uint[order.Length];
        for (int i = 0; i < order.Length; i++)
        {
            ref readonly ScatterInstance item = ref chunk.Instances[i];
            order[i] = i;
            keys[i] = Spread((uint)Math.Clamp(item.LocalXMillimeters / 4, 0, 0xFFFF)) | Spread((uint)Math.Clamp(item.LocalZMillimeters / 4, 0, 0xFFFF)) << 1;
        }
        Array.Sort(keys, order);
        return order;

        static uint Spread(uint value)
        {
            value = (value | value << 8) & 0x00FF00FF;
            value = (value | value << 4) & 0x0F0F0F0F;
            value = (value | value << 2) & 0x33333333;
            return (value | value << 1) & 0x55555555;
        }
    }

    /// <summary>Size in reference pixels where plants begin to thin out, and where the last one has gone.</summary>
    internal const float ThinStartPixels = 4, ThinEndPixels = 1;

    /// <summary>Share of the plants of this size that stays. It falls with the square of the distance, so their number on the screen stays the same.</summary>
    internal static float ShareAt(float pixels)
    {
        const float last = ThinEndPixels / ThinStartPixels * (ThinEndPixels / ThinStartPixels);
        float ratio = MathF.Min(pixels / ThinStartPixels, 1);
        return Math.Clamp((ratio * ratio - last) / (1 - last), 0, 1);
    }

    /// <summary>Factor for the size of an item, zero if it has gone.</summary>
    internal static float ScaleAt(float pixels, float rank, bool plant, bool landmark)
    {
        if (landmark) return 1;
        float share = ShareAt(pixels), shrink = RtsOverviewDetail.SceneryScale(share, rank);
        return plant && shrink > 0 ? shrink * MathF.Min(1 / MathF.Sqrt(share), MostGrowth) : shrink;
    }
}
