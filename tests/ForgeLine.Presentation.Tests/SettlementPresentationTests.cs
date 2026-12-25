using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class SettlementPresentationTests
{
    private static readonly Lazy<GeneratedMapPackage> Town = new(() =>
        GeneratedMapCompiler.Compile(new() { SettlementProfileId = SettlementGenerator.TownProfile }, new string('a', 64)));

    [Fact]
    public void BuildingsStayInTheOverviewWhilePlantsThinOut()
    {
        var plan = Town.Value.Definition.Settlement;
        int buildings = plan.Objects.Count(o => SettlementCatalog.Models[o.Model].Role is SettlementRole.Building or SettlementRole.Crop);
        var chunks = SettlementDecoration.CreateChunks(plan);
        var instances = chunks.Values.SelectMany(c => c.Instances).ToArray();
        Assert.Equal(plan.Objects.Count, instances.Length);
        Assert.Equal(plan.Objects.Count, instances.Select(i => i.StableId).Distinct().Count());
        int remaining = instances.Count(i => ChunkDecorationChunk.IncludedAt(1, i));
        Assert.InRange(remaining, buildings, buildings + (plan.Objects.Count - buildings) / 2);
    }

    [Fact]
    public void ObjectsKeepTheirPlaceSizeAndDirection()
    {
        var plan = Town.Value.Definition.Settlement;
        var chunks = SettlementDecoration.CreateChunks(plan);
        for (int index = 0; index < plan.Objects.Count; index += 97)
        {
            var item = plan.Objects[index];
            var model = SettlementCatalog.Models[item.Model];
            var coordinate = new ChunkCoordinate(item.X / 256_000, item.Z / 256_000);
            var (species, instances) = chunks[coordinate];
            var instance = instances.Single(i => (int)(i.StableId & 0xffffff) == index);
            var transform = new ChunkDecorationChunk(coordinate, species, instances).Transform(instance);
            Assert.Equal(new Vector3(item.X, item.Y, item.Z) / 1000, transform.PositionMeters);
            Assert.Equal(item.YawCentidegrees / 100f, transform.YawDegrees);
            Assert.Equal(model.AssetId, species[instance.SpeciesIndex].AssetId);
            Assert.Equal(model.Height * item.ScalePermille / 1_000_000f, transform.SizeMeters.Y, 3);
        }
    }

    [Fact]
    public void StreetsAreDrawnLikeRoadsInTheirOwnWidth()
    {
        var map = Town.Value.Definition;
        var terrain = Town.Value.CreateTerrain();
        var widths = CrossingVisualLayout.Create(map, terrain).Roads
            .Where(r => r.InfrastructureFeature.Kind == InfrastructurePresentationKind.RoadSegment)
            .Select(r => r.Transform.Scale.X).Distinct().ToHashSet();
        Assert.Contains(12, widths);
        Assert.All(map.Settlement.Streets, street => Assert.Contains(street.WidthMeters, widths));
    }
}
