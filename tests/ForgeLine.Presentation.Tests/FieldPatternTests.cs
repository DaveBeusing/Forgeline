using System.Numerics;
using System.Text.Json;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

/// <summary>Fields consist of equal pieces. They must not show it.</summary>
public sealed class FieldPatternTests
{
    private const float PieceMeters = 8;
    private static readonly string[] Crops = ["field_wheat", "field_crop", "field_furrow"];

    private sealed record Piece(Vector2 Place, ushort Yaw, byte Tint, SettlementObject Plan);

    [Fact]
    public void NeighbouringPiecesOfAFieldAreNeitherAGridNorTheSame()
    {
        var match = ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey);
        Piece[] pieces = [.. match.Battlefield.Settlement.Objects.Where(o => SettlementCatalog.Models[o.Model].Role == SettlementRole.Crop)
            .Select(o => new Piece(new Vector2(o.X, o.Z) / 1000, SettlementDecoration.Yaw(o), SettlementDecoration.Tint(o), o))];
        Assert.True(pieces.Length > 1000);
        var cells = pieces.ToLookup(piece => Cell(piece.Place));
        int pairs = 0, turned = 0, strong = 0;
        float largestChange = 0;
        foreach (Piece piece in pieces)
        {
            // Rows keep their direction.
            Assert.Equal(piece.Plan.YawCentidegrees % 18000, piece.Yaw % 18000);
            foreach (Piece other in Near(piece, 20))
            {
                float distance = Vector2.Distance(piece.Place, other.Place);
                if (distance < PieceMeters * 1.1f)
                {
                    pairs++;
                    if (piece.Yaw != other.Yaw) turned++;
                    // A step of more than four percent would show the edge between two pieces.
                    if (Math.Abs(piece.Tint - other.Tint) > 10) strong++;
                }
            }
            foreach (Piece other in Near(piece, 120)) largestChange = Math.Max(largestChange, Math.Abs(piece.Tint - other.Tint));
        }
        Assert.InRange(turned / (float)pairs, .3f, .7f);
        Assert.InRange(strong / (float)pairs, 0, .02f);
        // Across a whole field the brightness does change.
        Assert.InRange(largestChange, 25, 50);

        IEnumerable<Piece> Near(Piece piece, float reach)
        {
            int cellsAway = (int)MathF.Ceiling(reach / 128);
            var (x, z) = Cell(piece.Place);
            for (int dz = -cellsAway; dz <= cellsAway; dz++)
                for (int dx = -cellsAway; dx <= cellsAway; dx++)
                    foreach (Piece other in cells[(x + dx, z + dz)])
                        if (!ReferenceEquals(other, piece) && other.Plan.Model == piece.Plan.Model && Vector2.Distance(other.Place, piece.Place) < reach) yield return other;
        }

        static (int, int) Cell(Vector2 point) => ((int)MathF.Floor(point.X / 128), (int)MathF.Floor(point.Y / 128));
    }

    [Fact]
    public void NoMossGrowsOnFields()
    {
        // Moss is painted in patches of the same size everywhere. On a field they looked like plants in a pattern.
        foreach (string crop in Crops) Assert.True(SettlementDecoration.IsField(SettlementCatalog.AssetPrefix + crop));
        foreach (SettlementModel model in SettlementCatalog.Models)
            Assert.Equal(model.Role == SettlementRole.Crop, SettlementDecoration.IsField(model.AssetId));
        Assert.False(SettlementDecoration.IsField("mesh.world.vegetation.grass_clump"));
    }

    [Fact]
    public void FarFormsOfCropsKeepTheirOwnColour()
    {
        foreach (string crop in Crops)
        {
            int previous = int.MaxValue;
            foreach (string form in new[] { "", "_lod1", "_lod2" })
            {
                var (places, texture, triangles) = Read(crop + form);
                // The last two triangles only hold the bounds.
                Vector2[] used = [.. triangles.SkipLast(2).SelectMany(t => t).Select(i => texture[i] * 16)];
                var cell = new Vector2(MathF.Floor(used[0].X), MathF.Floor(used[0].Y));
                foreach (Vector2 point in used)
                {
                    // Small pictures of the atlas mix what lies at the border of two cells.
                    Assert.InRange(point.X - cell.X, .2f, .8f);
                    Assert.InRange(point.Y - cell.Y, .2f, .8f);
                }
                // A pixel is up to two meters wide here. If it covers a whole cell, the picture falls back to a mix of all cells.
                if (form.Length > 0)
                    foreach (int[] corners in triangles.SkipLast(2)) Assert.InRange(CellsPerMeter(corners), 0, .35f);
                // Turned pieces and other rows show other parts of it.
                Assert.True(used.Select(point => MathF.Round(point.X, 3)).Distinct().Count() > 8);
                Assert.True(triangles.Length < previous);
                previous = triangles.Length;

                // How fast the texture runs over the surface of a triangle, in cells of the atlas.
                float CellsPerMeter(int[] corners)
                {
                    Vector3 along = places[corners[1]] - places[corners[0]], other = places[corners[2]] - places[corners[0]];
                    Vector3 x = Vector3.Normalize(along), y = Vector3.Normalize(Vector3.Cross(Vector3.Cross(along, other), along));
                    Vector2 first = (texture[corners[1]] - texture[corners[0]]) * 16 / along.Length();
                    Vector2 second = ((texture[corners[2]] - texture[corners[0]]) * 16 - first * Vector3.Dot(other, x)) / Vector3.Dot(other, y);
                    return MathF.Max(first.Length(), second.Length());
                }
            }
        }
    }

    private static (Vector3[] Places, Vector2[] Texture, int[][] Triangles) Read(string name)
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "ForgeLine.sln"))) root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException();
        byte[] file = File.ReadAllBytes(Path.Combine(root, "assets/source/world/meshes/settlement", name + ".glb"));
        int length = BitConverter.ToInt32(file, 12), data = 28 + length;
        using JsonDocument document = JsonDocument.Parse(file.AsMemory(20, length));
        JsonElement json = document.RootElement, part = json.GetProperty("meshes")[0].GetProperty("primitives")[0];
        var (place, _, _) = Find(part.GetProperty("attributes").GetProperty("POSITION").GetInt32());
        var (texture, count, _) = Find(part.GetProperty("attributes").GetProperty("TEXCOORD_0").GetInt32());
        var (index, indices, type) = Find(part.GetProperty("indices").GetInt32());
        Vector2[] points = [.. Enumerable.Range(0, count).Select(i => new Vector2(BitConverter.ToSingle(file, texture + i * 8), BitConverter.ToSingle(file, texture + i * 8 + 4)))];
        Vector3[] places = [.. Enumerable.Range(0, count).Select(i => new Vector3(BitConverter.ToSingle(file, place + i * 12), BitConverter.ToSingle(file, place + i * 12 + 4), BitConverter.ToSingle(file, place + i * 12 + 8)))];
        int[] corners = [.. Enumerable.Range(0, indices).Select(i => type == 5125 ? BitConverter.ToInt32(file, index + i * 4) : BitConverter.ToUInt16(file, index + i * 2))];
        return (places, points, [.. corners.Chunk(3)]);

        (int Offset, int Count, int Type) Find(int accessor)
        {
            JsonElement values = json.GetProperty("accessors")[accessor], view = json.GetProperty("bufferViews")[values.GetProperty("bufferView").GetInt32()];
            return (data + Offset(view) + Offset(values), values.GetProperty("count").GetInt32(), values.GetProperty("componentType").GetInt32());
        }

        static int Offset(JsonElement element) => element.TryGetProperty("byteOffset", out JsonElement offset) ? offset.GetInt32() : 0;
    }
}
