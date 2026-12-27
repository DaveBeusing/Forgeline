using ForgeLine.Assets;
using Xunit;

namespace ForgeLine.Presentation.Tests.AssetResidency;

public sealed class MeshVertexPoolsTests
{
    private const RuntimeMeshAttributes Attributes = RuntimeMeshAttributes.Normal | RuntimeMeshAttributes.Uv0;

    // One separate triangle per value.
    private static RuntimeMeshData Mesh(params int[] triangles) => new(Attributes,
        [.. triangles.SelectMany(static t => new RuntimeMeshVertex[] { new(t, 0, 0, 0, 0, 1, 0, 0, 1, 0, 0, 1), new(t, 1, 0, 0, 0, 1, 0, 1, 1, 0, 0, 1), new(t + .5f, 0, 0, 0, 0, 1, 1, 0, 1, 0, 0, 1) })],
        [.. Enumerable.Range(0, triangles.Length * 3).Select(static i => (uint)i)], ["material.residency.main"], [new(0, triangles.Length * 3, 0)]);

    [Fact]
    public void RelatedMeshesShareOnePoolAndKeepEveryCorner()
    {
        RuntimeMeshData[] meshes = [Mesh([.. Enumerable.Range(0, 40)]), Mesh([.. Enumerable.Range(5, 40)]), Mesh([.. Enumerable.Range(500, 40)]), Mesh([.. Enumerable.Range(20, 10), .. Enumerable.Range(505, 30)]), Mesh(7, 7, 7)];
        var pools = new MeshVertexPools();
        for (int i = 0; i < meshes.Length; i++) pools.Add(AssetId.Parse($"mesh.test.m{i}"), meshes[i]);

        Assert.Equal(2, pools.Count);
        Assert.Equal(45 * 3, pools.Vertices(0).Length);
        // The fourth mesh belongs to the second pool, which gets a copy of the ten triangles from the first one.
        Assert.Equal(50 * 3, pools.Vertices(1).Length);
        for (int i = 0; i < meshes.Length; i++)
        {
            Assert.True(pools.TryGet(AssetId.Parse($"mesh.test.m{i}"), out MeshVertexPools.Mesh place));
            Assert.Equal(meshes[i].Indices.Count, place.Indices.Length);
            for (int corner = 0; corner < place.Indices.Length; corner++)
                Assert.Equal(meshes[i].Vertices[(int)meshes[i].Indices[corner]], pools.Vertices(place.Pool)[(int)place.Indices[corner]]);
        }
    }

    [Fact]
    public void TheSignOfAZeroIsKept()
    {
        var first = Mesh(1);
        var second = new RuntimeMeshData(Attributes, [.. first.Vertices.Select(static v => v with { Z = -0f })], [0, 1, 2], first.MaterialIds, first.Sections);
        var pools = new MeshVertexPools();
        pools.Add(AssetId.Parse("mesh.test.first"), first);
        pools.Add(AssetId.Parse("mesh.test.second"), second);
        Assert.True(pools.TryGet(AssetId.Parse("mesh.test.second"), out MeshVertexPools.Mesh place));
        Assert.True(float.IsNegative(pools.Vertices(place.Pool)[(int)place.Indices[0]].Z));
    }

    [Fact]
    public void AStateOfAMeshCostsOnlyWhatDiffersAndTheSharedBufferIsReleasedOnce()
    {
        using var fixture = new ResidencyFixture();
        using var graphics = new ResidencyDevice();
        fixture.Add("mesh.residency.tower", RuntimeAssetType.Mesh, Mesh([.. Enumerable.Range(0, 100)]).ToPayload(), ["material.residency.main"]);
        fixture.Add("mesh.residency.tower_damaged", RuntimeAssetType.Mesh, Mesh([.. Enumerable.Range(2, 100)]).ToPayload(), ["material.residency.main"]);
        var store = new ResidentAssetStore(graphics, fixture.Catalog());
        store.PrepareRequiredAssets(CancellationToken.None);

        Assert.True(store.TryGetMesh("mesh.residency.tower", out RuntimeMeshBuffers tower));
        Assert.True(store.TryGetMesh("mesh.residency.tower_damaged", out RuntimeMeshBuffers damaged));
        Assert.Same(tower.VertexBuffer, damaged.VertexBuffer);
        Assert.NotSame(tower.IndexBuffer, damaged.IndexBuffer);
        const int towers = 102 * 3 * RuntimeMeshData.VertexStride + 2 * 300 * sizeof(uint), triangle = 3 * RuntimeMeshData.VertexStride + 3 * sizeof(uint);
        Assert.Equal(towers + triangle, store.MaterialDiagnostics.ResidentMeshBytes);
        Assert.Equal(store.MaterialDiagnostics.ResidentMeshBytes, graphics.Buffers.Sum(static b => (long)b.Description.SizeInBytes));

        store.Dispose();
        Assert.All(graphics.Buffers, static b => Assert.True(b.Disposed));
        Assert.Equal(0, store.Prepared.Vertices.Count);
    }
}
