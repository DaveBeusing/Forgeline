using System.Numerics;
using System.Text.Json;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class ForestTests
{
    [Fact]
    public void TheCatalogMatchesTheAuthoredPlants()
    {
        string folder = Path.Combine(FindRepository(), "assets", "source", "world", "meshes", "forest");
        using var exports = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "exports.json")));
        Assert.Equal(exports.RootElement.EnumerateObject().Select(m => m.Name), ForestCatalog.Models.Select(m => m.Name));
        foreach (ForestModel model in ForestCatalog.Models)
        {
            JsonElement export = exports.RootElement.GetProperty(model.Name), size = export.GetProperty("sizeMeters");
            Assert.Equal((model.Width, model.Height, model.Width, model.Foot),
                (Millimeters(size[0]), Millimeters(size[1]), Millimeters(size[2]), Millimeters(export.GetProperty("footMeters"))));
            int[] triangles = [.. export.GetProperty("triangles").EnumerateArray().Select(t => t.GetInt32())];
            Assert.Equal(model.Plant == ForestPlant.Stump ? 3 : ForestCatalog.Levels, triangles.Length);
            if (model.Plant == ForestPlant.Tree) Assert.InRange(triangles[0], 1_500, 4_000);
            // Every level is much cheaper than the one before.
            for (int level = 1; level < triangles.Length; level++) Assert.True(triangles[level] < triangles[level - 1] * .8, $"{model.Name} level {level}");
            for (int level = 1; level < triangles.Length; level++) Assert.True(File.Exists(Path.Combine(folder, $"{model.Name}_lod{level}.asset.json")));
        }
        Assert.Equal(6, ForestCatalog.Models.Where(m => m.Plant == ForestPlant.Tree).Select(m => m.Name[..^2]).Distinct().Count());
        static int Millimeters(JsonElement value) => (int)Math.Round(value.GetDouble() * 1000);
    }

    [Fact]
    public void DetailLevelsFadeIntoEachOtherWithoutAJump()
    {
        (int Level, float Next) previous = SimpleInstanceRenderer.SelectForestLevel(2_000, 1);
        Assert.Equal((0, 0f), previous);
        for (float diameter = 2_000; diameter > 5; diameter *= .999f)
        {
            (int Level, float Next) current = SimpleInstanceRenderer.SelectForestLevel(diameter, 1);
            Assert.InRange(current.Level + current.Next - previous.Level - previous.Next, 0, .02f);
            previous = current;
        }
        Assert.Equal((3, 0f), previous);
        Assert.Equal((0, 0f), SimpleInstanceRenderer.SelectForestLevel(float.MaxValue, 1.25f));
    }

    [Theory]
    [InlineData("mesh.world.vegetation.conifer", false)]
    [InlineData("mesh.world.environment.broadleaf_asymmetric", false)]
    [InlineData("mesh.world.vegetation.scrub", false)]
    [InlineData("mesh.world.settlement.tree_autumn", true)]
    public void OlderMapsShowTheNewPlantsAtTheSameHeight(string asset, bool autumn)
    {
        var seen = new HashSet<string>();
        for (int i = 0; i < 200; i++)
        {
            string plant = ForestPalette.Replacement(asset, i / 200.0, out bool colored)!;
            Assert.Equal(autumn, colored);
            ForestModel model = Assert.IsType<ForestModel>(ForestCatalog.Find(plant));
            Vector3 size = ForestPalette.Size(model, 14);
            Assert.Equal(14, size.Y * (1 - ForestPalette.PivotHeight(model)), 3);
            Assert.Equal(size.X / size.Y, model.Width / (float)model.Height, 3);
            seen.Add(plant);
        }
        Assert.True(seen.Count > 3);
        Assert.Null(ForestPalette.Replacement("mesh.world.prop.rock", 0, out _));
    }

    [Fact]
    public void APlantOfAHandMadeMapKeepsItsPlaceAndTurn()
    {
        var tree = new RenderInstance(new EntityId(7, 1), new(new(10, 2, 30), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1), new(8, 24, 8)), new(1),
            RenderMaterialHandle.Default, RenderVisibilityMask.World, 7,
            WorldFeature: new(WorldVisualId.VegetationConifer, WorldPresentationKind.Vegetation, default, false));
        Assert.True(ForestPalette.TryDress(tree, out RenderInstance dressed));
        Assert.Equal((tree.Transform.Position, tree.Transform.Rotation), (dressed.Transform.Position, dressed.Transform.Rotation));
        Assert.StartsWith(ForestCatalog.AssetPrefix, dressed.Decoration.MeshAssetId, StringComparison.Ordinal);
        Assert.True(ForestPalette.TryDress(tree, out RenderInstance again) && again == dressed);
        Assert.False(ForestPalette.TryDress(dressed, out _));
        Assert.False(ForestPalette.TryDress(tree with { WorldFeature = new(WorldVisualId.VegetationGrassClump, WorldPresentationKind.Vegetation, default, false) }, out _));
    }

    private static string FindRepository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "ForgeLine.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException("The repository was not found.");
    }
}
