using System.Buffers.Binary;
using System.Numerics;
using ForgeLine.AssetCompiler;
using ForgeLine.Assets;
using Xunit;

namespace ForgeLine.Assets.Tests;

/// <summary>The compiler photographs a cube that has another color on every side.</summary>
public sealed class ViewSheetTests : IDisposable
{
    private const int Picture = 32, Yaws = 4, Pitches = 2;
    private static readonly Vector3[] Sides = [Vector3.UnitZ, Vector3.UnitX, -Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY];
    private static readonly byte[][] Colors = [[255, 0, 0], [0, 255, 0], [0, 0, 255], [255, 255, 0], [0, 255, 255], [255, 0, 255]];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "forgeline-view-sheet-" + Guid.NewGuid().ToString("N"));
    private string Source => Path.Combine(_root, "source");
    private string Runtime => Path.Combine(_root, "runtime");

    [Fact]
    public void EveryPictureShowsTheObjectFromItsDirection()
    {
        WriteCube();
        AssetCompilationResult result = AssetPipelineCompiler.Compile(Source, Runtime, clean: true);
        Assert.True(result.Success, string.Join('\n', result.Diagnostics));
        RuntimeAssetCatalog catalog = RuntimeAssetCatalog.Load(Runtime);
        RuntimeTextureData color = Texture(catalog, "texture.test.views"), normal = Texture(catalog, "texture.test.views_normal");
        Assert.Equal((Picture * Yaws, Picture * Pitches), (color.Width, color.Height));

        float half = MathF.Sqrt(3) * Picture / (Picture - 2);
        for (int yaw = 0; yaw < Yaws; yaw++)
        {
            int side = yaw, x = yaw * Picture + Picture / 2;
            Assert.Equal([.. Colors[side], 255], At(color, x, Picture / 2));
            byte[] surface = At(normal, x, Picture / 2);
            Vector3 seen = new Vector3(surface[0], surface[1], surface[2]) / 127.5f - Vector3.One;
            Assert.True(Vector3.Distance(seen, Sides[side]) < .02f, $"The normal of side {side} is {seen}.");
            // The middle of the side lies one meter in front of the middle of the cube, seen from ten degrees above.
            Assert.Equal(1 / MathF.Cos(10 * MathF.PI / 180) / half, surface[3] / 127.5f - 1, 1);
            Assert.Equal([.. Colors[4], 255], At(color, x, Picture + Picture / 2));
            Assert.Equal(0, At(color, yaw * Picture, 0)[3]);
        }

        RuntimeMeshData card = RuntimeMeshData.FromPayload(catalog.Read(AssetId.Parse("mesh.test.cube_lod2")).Payload);
        Assert.Equal(6, card.Indices.Count);
        Assert.Equal(1f / Yaws / (2 * half), ViewCard.SheetPerMeter(card)!.Value, 4);
        Assert.Null(ViewCard.SheetPerMeter(RuntimeMeshData.FromPayload(catalog.Read(AssetId.Parse("mesh.test.cube")).Payload)));
        Assert.All(card.Vertices, vertex =>
        {
            Assert.Equal((Yaws, Pitches), (vertex.NormalX, vertex.NormalY));
            Assert.Equal((1f / Yaws, 1f / Pitches), (vertex.NormalZ, vertex.TangentZ));
            Assert.Equal(half + 1, vertex.TangentW, 4);
            Assert.True(Vector3.Distance(new Vector3(0, 1, 0), new Vector3(vertex.X, vertex.Y, vertex.Z) - new Vector3(vertex.TangentX, vertex.TangentY, 0) * half) < 1e-4f);
        });
        // The renderer scales every level by its bounds.
        Assert.Equal(catalog.Get(AssetId.Parse("mesh.test.cube_lod1")).Bounds, catalog.Get(AssetId.Parse("mesh.test.cube_lod2")).Bounds);
        Assert.True(RuntimeMaterialData.FromPayload(catalog.Read(AssetId.Parse("material.test.views")).Payload).Views);
    }

    [Fact]
    public void TheSameObjectsGiveTheSamePictures()
    {
        WriteCube();
        Assert.True(AssetPipelineCompiler.Compile(Source, Runtime, clean: true).Success);
        string[] first = Hashes();
        AssetCompilationResult again = AssetPipelineCompiler.Compile(Source, Runtime);
        Assert.Equal(0, again.CompiledCount);
        Assert.True(AssetPipelineCompiler.Compile(Source, Runtime, clean: true).Success);
        Assert.Equal(first, Hashes());

        string[] Hashes() => [.. RuntimeAssetCatalog.Load(Runtime).Manifest.Assets.Select(static asset => asset.RuntimeHash!)];
    }

    [Theory]
    [InlineData("\"viewsOf\": \"mesh.test.cube_lod1\"", "\"viewsOf\": \"mesh.test.sphere\"", "cube_lod2.asset.json")]
    [InlineData("\"picture\": 32", "\"picture\": 30", "cube.views.json")]
    public void AWrongSheetIsRefused(string text, string replacement, string file)
    {
        WriteCube();
        string path = Path.Combine(Source, file);
        File.WriteAllText(path, File.ReadAllText(path).Replace(text, replacement, StringComparison.Ordinal));
        AssetCompilationResult result = AssetPipelineCompiler.Compile(Source, Runtime, clean: true);
        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, static d => d.Code == "ASSET053");
    }

    [Fact]
    public void NeighbouringDirectionsHaveAxesThatFormAPicture()
    {
        for (int pitch = 0; pitch < 4; pitch++)
            for (int yaw = 0; yaw < 8; yaw++)
            {
                Vector3 direction = ViewCard.Direction(yaw, pitch, 8, 4);
                (Vector3 right, Vector3 up) = ViewCard.Axes(direction);
                Assert.Equal(1, direction.Length(), 4);
                Assert.True(up.Y > 0);
                Assert.True(Vector3.Distance(Vector3.Cross(right, up), direction) < 1e-4f);
            }
    }

    private static RuntimeTextureData Texture(RuntimeAssetCatalog catalog, string id) => RuntimeTextureData.FromPayload(catalog.Read(AssetId.Parse(id)).Payload);

    private static byte[] At(RuntimeTextureData texture, int x, int y) => [.. texture.Mips[0].Pixels.Skip(y * texture.Mips[0].RowPitch + x * 4).Take(4)];

    private void WriteCube()
    {
        Directory.CreateDirectory(Source);
        var image = new byte[18 + 6 * 4];
        image[2] = 2; image[12] = 6; image[14] = 1; image[16] = 32; image[17] = 0x28;
        for (int i = 0; i < 6; i++) { image[18 + i * 4] = Colors[i][2]; image[19 + i * 4] = Colors[i][1]; image[20 + i * 4] = Colors[i][0]; image[21 + i * 4] = 255; }
        File.WriteAllBytes(Path.Combine(Source, "colors.tga"), image);

        using var data = new MemoryStream();
        void Put(params ReadOnlySpan<float> values) { foreach (float value in values) data.Write(BitConverter.GetBytes(value)); }
        foreach (Vector3 side in Sides)
        {
            Vector3 right = MathF.Abs(side.Y) > .5f ? Vector3.UnitX : new(side.Z, 0, -side.X), up = Vector3.Cross(side, right);
            foreach ((int a, int b) in ((int, int)[])[(-1, -1), (1, -1), (1, 1), (-1, 1)]) { Vector3 point = side + right * a + up * b + Vector3.UnitY; Put(point.X, point.Y, point.Z); }
        }
        foreach (Vector3 side in Sides) for (int i = 0; i < 4; i++) Put(side.X, side.Y, side.Z);
        for (int side = 0; side < 6; side++) for (int i = 0; i < 4; i++) Put((side + .5f) / 6, .5f);
        Span<byte> index = stackalloc byte[2];
        for (int side = 0; side < 6; side++)
            foreach (int corner in (int[])[0, 1, 2, 0, 2, 3]) { BinaryPrimitives.WriteUInt16LittleEndian(index, (ushort)(side * 4 + corner)); data.Write(index); }
        string buffer = Convert.ToBase64String(data.ToArray());
        File.WriteAllText(Path.Combine(Source, "cube.gltf"), $$"""
            { "asset": { "version": "2.0" }, "scene": 0, "scenes": [ { "nodes": [ 0 ] } ], "nodes": [ { "mesh": 0 } ], "materials": [ { "name": "surface" } ],
              "meshes": [ { "primitives": [ { "attributes": { "POSITION": 0, "NORMAL": 1, "TEXCOORD_0": 2 }, "indices": 3, "material": 0 } ] } ],
              "buffers": [ { "byteLength": {{data.Length}}, "uri": "data:application/octet-stream;base64,{{buffer}}" } ],
              "bufferViews": [ { "buffer": 0, "byteOffset": 0, "byteLength": 288 }, { "buffer": 0, "byteOffset": 288, "byteLength": 288 },
                { "buffer": 0, "byteOffset": 576, "byteLength": 192 }, { "buffer": 0, "byteOffset": 768, "byteLength": 72 } ],
              "accessors": [ { "bufferView": 0, "componentType": 5126, "count": 24, "type": "VEC3", "min": [-1, 0, -1], "max": [1, 2, 1] },
                { "bufferView": 1, "componentType": 5126, "count": 24, "type": "VEC3" }, { "bufferView": 2, "componentType": 5126, "count": 24, "type": "VEC2" },
                { "bufferView": 3, "componentType": 5123, "count": 36, "type": "SCALAR" } ] }
            """);
        Write("colors", """{ "id": "texture.test.colors", "type": "texture", "source": "colors.tga", "textureUsage": "baseColor", "textureColorSpace": "srgb" }""");
        Write("surface", """{ "id": "material.test.surface", "type": "material", "source": "surface.material.json" }""");
        File.WriteAllText(Path.Combine(Source, "surface.material.json"), """{ "baseColorTexture": "texture.test.colors" }""");
        Write("cube", """
            { "id": "mesh.test.cube", "type": "mesh", "source": "cube.gltf", "materialReferences": [ "material.test.surface" ],
              "lods": [ { "level": 1, "assetId": "mesh.test.cube_lod1", "maxDistance": 10 }, { "level": 2, "assetId": "mesh.test.cube_lod2", "maxDistance": 20 } ] }
            """);
        Write("cube_lod1", """{ "id": "mesh.test.cube_lod1", "type": "mesh", "source": "cube.gltf", "materialReferences": [ "material.test.surface" ] }""");
        Write("cube_lod2", """{ "id": "mesh.test.cube_lod2", "type": "mesh", "source": "cube.views.json", "viewsOf": "mesh.test.cube_lod1", "materialReferences": [ "material.test.views" ] }""");
        File.WriteAllText(Path.Combine(Source, "cube.views.json"),
            """{ "picture": 32, "yaws": 4, "pitches": 2, "columns": 1, "materials": [ "material.test.surface" ], "meshes": [ "mesh.test.cube_lod1" ] }""");
        foreach ((string name, string usage, string space) in ((string, string, string)[])[("views", "baseColor", "srgb"), ("views_normal", "normal", "linear"), ("views_orm", "orm", "linear")])
            Write(name, $$"""{ "id": "texture.test.{{name}}", "type": "texture", "source": "cube.views.json", "textureUsage": "{{usage}}", "textureColorSpace": "{{space}}" }""");
        Write("views_material", """{ "id": "material.test.views", "type": "material", "source": "views.material.json" }""");
        File.WriteAllText(Path.Combine(Source, "views.material.json"),
            """{ "baseColorTexture": "texture.test.views", "normalTexture": "texture.test.views_normal", "ormTexture": "texture.test.views_orm", "views": true }""");

        void Write(string name, string text) => File.WriteAllText(Path.Combine(Source, name + ".asset.json"), text);
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
