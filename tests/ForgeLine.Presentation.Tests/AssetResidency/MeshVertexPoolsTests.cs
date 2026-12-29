using ForgeLine.Assets;
using ForgeLine.Graphics;
using ForgeLine.Presentation.Tests.RenderSubmission;
using System.Runtime.InteropServices;
using Xunit;

namespace ForgeLine.Presentation.Tests.AssetResidency;

public sealed class MeshVertexPoolsTests
{
    [Fact]
    public void FrozenAndRetiredPoolsDropConstructionStorageAndCanStartAgain()
    {
        using var fixture = new ResidencyFixture();
        var catalog = fixture.Catalog();
        RuntimeMeshData source = Mesh([.. Enumerable.Range(0, 1000)]);
        AssetId id = AssetId.Parse("mesh.test.frozen");
        var pools = new MeshVertexPools();
        for (int generation = 0; generation < 2; generation++)
        {
            pools.Add(id, source); pools.Freeze();
            Assert.Throws<InvalidOperationException>(() => pools.Add(AssetId.Parse("mesh.test.late"), source));
            Assert.True(pools.TryGet(id, out var mesh));
            for (int corner = 0; corner < mesh.Indices.Length; corner++)
                Assert.Equal(source.Vertices[(int)source.Indices[corner]], pools.Vertices(mesh.Pool)[(int)mesh.Indices[corner]]);
            long published = (long)source.Vertices.Count * RuntimeMeshData.VertexStride + (long)source.Indices.Count * sizeof(uint);
            // Published lists retain their ordinary growth capacity; the construction dictionary must be gone.
            long maximumPublishedCapacity = (long)source.Vertices.Count * RuntimeMeshData.VertexStride * 2 +
                (long)source.Indices.Count * sizeof(uint) + 4096;
            Assert.InRange(new SettlementAssetMemoryCensus(catalog).PoolBackingArrayBytes(pools), published, maximumPublishedCapacity);
            pools.Clear();
            Assert.False(pools.TryGet(id, out _));
            Assert.Equal(0, pools.Count);
            Assert.InRange(new SettlementAssetMemoryCensus(catalog).PoolBackingArrayBytes(pools), 0L, 1024L);
        }
    }

    [Fact]
    public void WithStreamingOnlyPoolsThatSaveMuchKeepMeshesThatCanBeReplaced()
    {
        AssetId alone = AssetId.Parse("mesh.test.alone"), last = AssetId.Parse("mesh.test.last");
        AssetId[] states = [.. Enumerable.Range(0, 3).Select(static state => AssetId.Parse($"mesh.test.state{state}"))];
        var meshes = new Dictionary<AssetId, RuntimeMeshData>
        {
            [alone] = Mesh([.. Enumerable.Range(1000, 40)]), [last] = Mesh([.. Enumerable.Range(2000, 40)]),
            [states[0]] = Mesh([.. Enumerable.Range(0, 100)]), [states[1]] = Mesh([.. Enumerable.Range(1, 100)]), [states[2]] = Mesh([.. Enumerable.Range(2, 100)])
        };
        var pools = new MeshVertexPools();
        foreach ((AssetId id, RuntimeMeshData mesh) in meshes) pools.Add(id, mesh);
        Assert.Equal(3, pools.Count);
        pools.Separate(id => id != last, id => meshes[id].Vertices.Count);
        pools.Freeze();
        Assert.False(pools.TryGet(alone, out _));
        Assert.True(pools.TryGet(last, out _));
        Assert.All(states, id => Assert.True(pools.TryGet(id, out _)));
        // The emptied pool takes no memory, and the numbers of the others stay.
        Assert.True(pools.Vertices(0).IsEmpty);
        Assert.False(pools.Vertices(1).IsEmpty);
        Assert.False(pools.Vertices(2).IsEmpty);
        Assert.Throws<InvalidOperationException>(() => pools.Separate(static _ => true, static _ => 0));
    }

    [Fact]
    public void StreamedPooledMeshesDropOnlyTheirIndicesAndCanReturnWithEveryCorner()
    {
        using var fixture = new ResidencyFixture();
        RuntimeMeshData first = Mesh([.. Enumerable.Range(0, 40)]), second = Mesh([.. Enumerable.Range(2, 40)]), coarse = Mesh(0);
        fixture.Add("mesh.residency.fine_a", RuntimeAssetType.Mesh, first.ToPayload(), ["material.residency.main"]);
        fixture.Add("mesh.residency.fine_b", RuntimeAssetType.Mesh, second.ToPayload(), ["material.residency.main"]);
        fixture.Add("mesh.residency.coarse", RuntimeAssetType.Mesh, coarse.ToPayload(), ["material.residency.main"]);
        using var graphics = new CaptureDevice();
        using var store = new ResidentAssetStore(graphics, fixture.Catalog(), streaming: new(128 * 1024 * 1024));
        const System.Reflection.BindingFlags access = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var stands = (Dictionary<AssetId, AssetId>)typeof(ResidentAssetStore).GetField("_coarsest", access)!.GetValue(store)!;
        AssetId a = AssetId.Parse("mesh.residency.fine_a"), b = AssetId.Parse("mesh.residency.fine_b"), c = AssetId.Parse("mesh.residency.coarse");
        stands.Add(a, c); stands.Add(b, c);
        store.PrepareRequiredAssets(TestContext.Current.CancellationToken);
        long initial = store.MaterialDiagnostics.ResidentMeshBytes;
        var show = typeof(ResidentAssetStore).GetMethod("ShowMesh", access)!;
        var drop = typeof(ResidentAssetStore).GetMethod("DropMesh", access)!;
        // Drive the render-owner publication callbacks directly, isolating GPU ownership from asynchronous scheduling.
        show.Invoke(store, [new StreamedMesh(a, 0), first]);
        show.Invoke(store, [new StreamedMesh(b, 0), second]);
        Assert.True(store.TryGetMesh(a.Value, out var fineA)); Assert.True(store.TryGetMesh(b.Value, out var fineB));
        Assert.Same(fineA.VertexBuffer, fineB.VertexBuffer);
        Assert.NotSame(fineA.IndexBuffer, fineB.IndexBuffer);
        long both = store.MaterialDiagnostics.ResidentMeshBytes;
        drop.Invoke(store, [new StreamedMesh(a, 0)]);
        Assert.Equal(0, ((SubmissionGraphics.FakeGraphicsBuffer)fineB.VertexBuffer).DisposeCount);
        Assert.Equal(0, ((SubmissionGraphics.FakeGraphicsBuffer)fineB.IndexBuffer).DisposeCount);
        Assert.Equal(1, ((SubmissionGraphics.FakeGraphicsBuffer)fineA.IndexBuffer).DisposeCount);
        Assert.Equal(both - (long)fineA.IndexBuffer.Description.SizeInBytes, store.MaterialDiagnostics.ResidentMeshBytes);
        Assert.True(store.TryGetMesh(a.Value, out var fallback)); Assert.True(fallback.IndexCount < fineA.IndexCount);
        show.Invoke(store, [new StreamedMesh(a, 0), first]);
        Assert.True(store.TryGetMesh(a.Value, out var returned)); Assert.Same(fineB.VertexBuffer, returned.VertexBuffer);
        var vertices = MemoryMarshal.Cast<byte, RuntimeMeshVertex>(((SubmissionGraphics.FakeGraphicsBuffer)returned.VertexBuffer).LastUpload);
        var indices = MemoryMarshal.Cast<byte, uint>(((SubmissionGraphics.FakeGraphicsBuffer)returned.IndexBuffer).LastUpload);
        for (int corner = 0; corner < indices.Length; corner++) Assert.Equal(first.Vertices[(int)first.Indices[corner]], vertices[(int)indices[corner]]);
        Assert.Equal(both, store.MaterialDiagnostics.ResidentMeshBytes);
        Assert.True(initial < both);
        store.Dispose();
        Assert.All(graphics.Inner.Buffers, buffer => Assert.Equal(1, buffer.DisposeCount));
    }

    [Fact]
    public void SharedMeshesKeepTheirOwnBoundsAndALaterIndexFailureDoesNotReleaseThePool()
    {
        using var fixture = new ResidencyFixture();
        RuntimeMeshData first = Mesh([.. Enumerable.Range(0, 100)]), second = Mesh([.. Enumerable.Range(2, 100)]);
        fixture.Add("mesh.residency.tower", RuntimeAssetType.Mesh, first.ToPayload(), ["material.residency.main"]);
        fixture.Add("mesh.residency.tower_damaged", RuntimeAssetType.Mesh, second.ToPayload(), ["material.residency.main"]);
        fixture.Add("material.residency.foliage", RuntimeAssetType.Material,
            """{"baseColorTexture":"texture.residency.color","foliage":true}"""u8.ToArray(), ["texture.residency.color"]);
        using var graphics = new CaptureDevice();
        using var store = new ResidentAssetStore(graphics, fixture.Catalog()); // CPU preparation completes and freezes before any upload.
        Assert.True(store.TryGetMesh("mesh.residency.tower", out var a));
        graphics.Inner.FailBufferCreation = graphics.Inner.Buffers.Count + 1;
        Assert.Throws<InvalidOperationException>(() => store.TryGetMesh("mesh.residency.tower_damaged", out _));
        Assert.Equal(0, ((SubmissionGraphics.FakeGraphicsBuffer)a.VertexBuffer).DisposeCount);
        graphics.Inner.FailBufferCreation = 0;
        Assert.True(store.TryGetMesh("mesh.residency.tower_damaged", out var b));
        Assert.Same(a.VertexBuffer, b.VertexBuffer);
        Assert.Equal(0, a.Lowest.X); Assert.Equal(99.5f, a.Highest.X);
        Assert.Equal(2, b.Lowest.X); Assert.Equal(101.5f, b.Highest.X);
        Check(first, a); Check(second, b);
        var material = store.ResolveMaterial("material.residency.foliage");
        Assert.True(material.Foliage); Assert.True(material.TableIndex > 0);
        Assert.True(graphics.Inner.Materials.Live > 0);
        store.Dispose();
        Assert.All(graphics.Inner.Buffers, buffer => Assert.Equal(1, buffer.DisposeCount));
        Assert.Equal(0, graphics.Inner.Materials.Live);

        static void Check(RuntimeMeshData source, RuntimeMeshBuffers mesh)
        {
            var vertices = MemoryMarshal.Cast<byte, RuntimeMeshVertex>(((SubmissionGraphics.FakeGraphicsBuffer)mesh.VertexBuffer).LastUpload);
            var indices = MemoryMarshal.Cast<byte, uint>(((SubmissionGraphics.FakeGraphicsBuffer)mesh.IndexBuffer).LastUpload);
            Assert.Equal(source.Indices.Count, indices.Length);
            for (int corner = 0; corner < indices.Length; corner++)
                Assert.Equal(source.Vertices[(int)source.Indices[corner]], vertices[(int)indices[corner]]);
        }
    }

    [Fact]
    public void PublishedPoolsRejectFurtherVerticesUntilReleased()
    {
        var pools = new MeshVertexPools(); pools.Add(AssetId.Parse("mesh.test.first"), Mesh(1)); pools.Freeze();
        Assert.Throws<InvalidOperationException>(() => pools.Add(AssetId.Parse("mesh.test.late"), Mesh(2)));
        pools.Clear(); pools.Add(AssetId.Parse("mesh.test.next"), Mesh(2)); Assert.Equal(1, pools.Count);
    }

    private sealed class CaptureDevice : IGraphicsDevice
    {
        internal SubmissionGraphics.FakeGraphicsDevice Inner { get; } = new() { CaptureUploads = true };
        public GraphicsDiagnostics Diagnostics => new(new("test",0,true,"test",false), default);
        public IGraphicsPipeline CreateGraphicsPipeline(GraphicsPipelineDescription description) => Inner.CreateGraphicsPipeline(description);
        public IGraphicsBuffer CreateBuffer(GraphicsBufferDescription description) => Inner.CreateBuffer(description);
        public IGraphicsTexture CreateTexture(GraphicsTextureData data) => Inner.CreateTexture(data);
        public IGraphicsMaterial CreateMaterial(GraphicsMaterialDescription description) => Inner.CreateMaterial(description);
        public void RenderFrame(GraphicsColor clear, Action<IGraphicsCommandContext>? record = null) => Inner.RenderFrame(clear, record);
        public void Resize(int width,int height) { } public void WaitForIdle() { } public void Dispose() => Inner.Dispose();
    }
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
