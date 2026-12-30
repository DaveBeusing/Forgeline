using System.Text.Json.Nodes;
using ForgeLine.AssetCompiler;
using ForgeLine.Assets;
using Xunit;

namespace ForgeLine.Assets.Tests;

public sealed class GroundSurfaceTests
{
    private static readonly string[] Names = ["bedrock", "concrete_base", "cracked_earth", "crushed_gravel", "dark_ash", "dry_dirt", "rocky_scrub"];
    private static readonly string[] Winter = ["fresh_snow", "trampled_snow", "frozen_mud"], Autumn = ["golden_grass", "wet_dirt", "mossy_concrete"];
    private static readonly string[] Desert = ["fine_sand", "packed_sand", "gravel_plain", "dry_riverbed", "desert_rock"];

    [Fact]
    public void GroundHasReliefTilesWithoutASeamAndHidesItsRepetition()
    {
        string textures = Path.Combine(AppContext.BaseDirectory, "../../../../../assets/source/world/textures");
        (string Folder, string Name)[] surfaces = [.. Names.Select(name => ("terrain", name)), .. Winter.Select(name => ("winter", name)), .. Autumn.Select(name => ("autumn", name)),
            .. Desert.Select(name => ("desert", name))];
        string root = Path.Combine(Path.GetTempPath(), "forgeline-ground-" + Guid.NewGuid().ToString("N"));
        string source = Path.Combine(root, "source"), runtime = Path.Combine(root, "runtime");
        Directory.CreateDirectory(source);
        try
        {
            foreach (var (climate, name) in surfaces)
                foreach (string file in new[] { name, name + "_production_orm" })
                {
                    var definition = JsonNode.Parse(File.ReadAllText(Path.Combine(textures, climate, file + ".asset.json")))!;
                    string picture = definition["source"]!.GetValue<string>();
                    Assert.Contains("ground/", picture, StringComparison.Ordinal);
                    File.Copy(Path.Combine(textures, climate, picture), Path.Combine(source, file + ".png"));
                    definition["source"] = file + ".png";
                    definition["textureFormat"] = "rgba8Unorm";
                    File.WriteAllText(Path.Combine(source, file + ".asset.json"), definition.ToJsonString());
                }
            var result = AssetPipelineCompiler.Compile(source, runtime, clean: true);
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
            var catalog = RuntimeAssetCatalog.Load(runtime);
            foreach (var (climate, name) in surfaces)
            {
                float[,] color = Channel(catalog, $"texture.world.{climate}.{name}", 1), height = Channel(catalog, $"texture.world.{climate}.{name}_orm", 2);
                // The height decides which material wins at a border, so it has to use its range.
                Assert.True(Spread(height) > 20, $"{name}: height spreads by {Spread(height):F1}");
                foreach (float[,] map in new[] { color, height })
                {
                    var (seam, inside) = Seam(map);
                    Assert.True(seam <= inside * 1.35f + 1, $"{name}: seam {seam:F1}, inside {inside:F1}");
                }
                // Patches of 3 to 4 m are what the eye finds again in the next tile.
                float patches = Spread(Shrink(color, 128));
                Assert.True(patches < 4.5f, $"{name}: patches spread by {patches:F1}");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static float[,] Channel(RuntimeAssetCatalog catalog, string id, int channel)
    {
        var mip = RuntimeTextureData.FromPayload(catalog.Read(AssetId.Parse(id)).Payload).Mips[0];
        var map = new float[mip.Height, mip.Width];
        for (int y = 0; y < mip.Height; y++)
            for (int x = 0; x < mip.Width; x++) map[y, x] = mip.Pixels[y * mip.RowPitch + x * 4 + channel];
        return map;
    }

    private static float[,] Shrink(float[,] map, int block)
    {
        var small = new float[map.GetLength(0) / block, map.GetLength(1) / block];
        for (int y = 0; y < map.GetLength(0); y++)
            for (int x = 0; x < map.GetLength(1); x++) small[y / block, x / block] += map[y, x] / (block * block);
        return small;
    }

    private static float Spread(float[,] map)
    {
        float[] values = [.. map.Cast<float>()];
        float mean = values.Average();
        return MathF.Sqrt(values.Average(v => (v - mean) * (v - mean)));
    }

    /// <summary>Average step from the last to the first row and column, and the largest one between other neighbors.</summary>
    private static (float Seam, float Inside) Seam(float[,] map)
    {
        int size = map.GetLength(0);
        float Step(int line, bool rows)
        {
            float sum = 0;
            int next = (line + 1) % size;
            for (int i = 0; i < size; i++) sum += rows ? MathF.Abs(map[line, i] - map[next, i]) : MathF.Abs(map[i, line] - map[i, next]);
            return sum / size;
        }
        return (MathF.Max(Step(size - 1, true), Step(size - 1, false)), Enumerable.Range(0, size - 1).Max(line => MathF.Max(Step(line, true), Step(line, false))));
    }
}
