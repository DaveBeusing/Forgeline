using System.Buffers.Binary;
using ForgeLine.Assets;
using Xunit;

namespace ForgeLine.Presentation.Tests.AssetResidency;

public sealed class AssetResidencyTests
{
    [Theory]
    [InlineData(TextureDetailQuality.Full, false, 8)]
    [InlineData(TextureDetailQuality.Quarter, false, 2)]
    [InlineData(TextureDetailQuality.Half, true, 4)]
    [InlineData(TextureDetailQuality.Quarter, true, 4)]
    public void ThePicturesOfDistantHousesLoseAtMostOneLevel(TextureDetailQuality quality, bool views, int width)
    {
        using var fixture = new ResidencyFixture();
        if (views) fixture.Add("material.residency.views", RuntimeAssetType.Material,
            """{"baseColorTexture":"texture.residency.color","baseColorFactor":[1,1,1,1],"metallicFactor":0,"roughnessFactor":1,"emissiveMultiplier":0,"uvScale":[1,1],"views":true}"""u8.ToArray(), ["texture.residency.color"]);
        using var device = new ResidencyDevice();
        using var resources = new RuntimeWorldAssetResources(device, fixture.Catalog(), quality);
        resources.PrepareRequiredAssets(TestContext.Current.CancellationToken);
        Assert.Equal(width, device.Textures.Max(static texture => texture.Description.Width));
    }

    [Fact]
    public void DerivedTextureEntriesPublishTogetherKeepOverridesAndUnregisterBeforeTheirOwnerLeaves()
    {
        using var fixture = new ResidencyFixture(); using var graphics = new ResidencyDevice();
        var catalog = fixture.Catalog(); using var store = new ResidentAssetStore(graphics, catalog, streaming: new(128 * 1024 * 1024));
        store.PrepareRequiredAssets(TestContext.Current.CancellationToken);
        var source = store.ResolveMaterial("material.residency.main").Entry!;
        var first = new DerivedEntry(source.Description with { Metallic = .17f, UvScale = new(3, 5) });
        var second = new DerivedEntry(source.Description with { Metallic = .71f, BaseColor = source.Description.Normal });
        store.RegisterTextureDependent(source, first); store.RegisterTextureDependent(source, first); store.RegisterTextureDependent(source, second);
        Assert.Throws<ArgumentException>(() => store.RegisterTextureDependent(first, second));
        AssetId id = AssetId.Parse("texture.residency.color"); RuntimeTextureData data = RuntimeTextureData.FromPayload(catalog.Read(id).Payload);
        var show = typeof(ResidentAssetStore).GetMethod("ShowTexture", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        show.Invoke(store, [new StreamedTexture(id, data, 0), data, 1]);
        Assert.Same(source.Description.BaseColor, first.Description.BaseColor);
        Assert.Same(source.Description.Normal, second.Description.BaseColor); // Intentional texture override stays owned by the derived entry.
        Assert.Equal(.17f, first.Description.Metallic); Assert.Equal(new System.Numerics.Vector2(3, 5), first.Description.UvScale);
        Assert.Equal(1, first.Updates); Assert.Equal(0, second.Updates);
        store.UnregisterTextureDependent(source, first); store.UnregisterTextureDependent(source, first); first.Dispose();
        store.UnregisterTextureDependent(source, second); second.Dispose();
        // The store remains alive for another facade: a later publication must not revisit retired derived entries.
        show.Invoke(store, [new StreamedTexture(id, data, 0) { Resident = 1 }, data, 2]);
        Assert.Equal(1, first.Updates); Assert.Equal(0, second.Updates);
    }

    private sealed class DerivedEntry(ForgeLine.Graphics.GraphicsMaterialDescription description) : ForgeLine.Graphics.IGraphicsMaterial
    {
        private bool _disposed;
        public int Index => 0;
        public ForgeLine.Graphics.GraphicsMaterialDescription Description { get; private set; } = description;
        internal int Updates;
        public void Update(ForgeLine.Graphics.GraphicsMaterialDescription next)
        {
            ObjectDisposedException.ThrowIf(_disposed, this); Description = next; Updates++;
        }
        public void Dispose() => _disposed = true;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReaderShutdownJoinsAndDiscardsLateResultsWithoutPublishingFailedReads(bool missing)
    {
        using var fixture = new ResidencyFixture(); using var graphics = new ResidencyDevice();
        var catalog = fixture.Catalog(); AssetId id = AssetId.Parse("texture.residency.color");
        RuntimeTextureData data = RuntimeTextureData.FromPayload(catalog.Read(id).Payload);
        using var streamer = new AssetStreamer(graphics, catalog, new(128 * 1024 * 1024));
        streamer.Add(id, data, 0, data.Mips.Count - 1);
        streamer.AddMaterial(1, [id, null, null, null], System.Numerics.Vector2.One);
        if (missing) fixture.DeleteContainers();
        streamer.Want(AssetId.Parse("mesh.residency.main"), 1, 1024);
        streamer.Plan(_ => throw new InvalidOperationException("No meshes were queued."));
        const System.Reflection.BindingFlags access = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        object results = typeof(AssetStreamer).GetField("_results", access)!.GetValue(streamer)!;
        int Count() => (int)results.GetType().GetProperty("Count")!.GetValue(results)!;
        var reader = (Thread)typeof(AssetStreamer).GetField("_reader", access)!.GetValue(streamer)!;
        Assert.True(SpinWait.SpinUntil(() => Count() > 0, TimeSpan.FromSeconds(10)));
        Assert.True(reader.IsAlive);
        int publications = 0;
        if (missing)
        {
            Assert.Throws<FileNotFoundException>(() => streamer.Advance((_, _, _) => publications++, (_, _) => publications++, behindScreen: true));
            Assert.Equal(0, publications);
        }
        // A successful late result is deliberately left queued when the final owner goes away.
        streamer.Dispose();
        Assert.False(reader.IsAlive); Assert.Equal(0, Count()); Assert.Equal(0, publications);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheFirstViewLoadsWhatItShowsAndNothingElse(bool missing)
    {
        using var fixture = new ResidencyFixture(); using var graphics = new ResidencyDevice();
        AssetId source = AssetId.Parse("texture.residency.color");
        byte[] payload = fixture.Catalog().Read(source).Payload;
        AssetId[] ids = [.. Enumerable.Range(0, 60).Select(number => AssetId.Parse($"texture.residency.view{number}"))];
        foreach (AssetId id in ids) fixture.Add(id.Value, RuntimeAssetType.Texture, payload);
        var catalog = fixture.Catalog();
        RuntimeTextureData data = RuntimeTextureData.FromPayload(payload);
        using var streamer = new AssetStreamer(graphics, catalog, new(128 * 1024 * 1024));
        for (int number = 0; number < ids.Length; number++)
        {
            streamer.Add(ids[number], data, 0, data.Mips.Count - 1);
            streamer.AddMaterial(number + 1, [ids[number], null, null, null], System.Numerics.Vector2.One);
        }
        // Every third one is in the picture.
        for (int number = 0; number < ids.Length; number += 3) streamer.Want(AssetId.Parse("mesh.residency.main"), number + 1, 1024);
        if (missing) fixture.DeleteContainers();

        var shown = new List<AssetId>();
        void Load()
        {
            streamer.Plan(_ => throw new InvalidOperationException("No meshes were queued."));
            streamer.Settle(TimeSpan.FromSeconds(30), (texture, _, level) => { Assert.Equal(0, level); shown.Add(texture.Id); }, (_, _) => Assert.Fail("No meshes were queued."));
        }
        if (missing) { Assert.Throws<FileNotFoundException>(Load); return; }
        Load();

        Assert.True(streamer.Settled);
        Assert.Equal(ids.Where((_, number) => number % 3 == 0).Select(static id => id.Value).Order(), shown.Select(static id => id.Value).Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FoliageBaseColorLevelPublicationInvalidatesItsKeptShadow(bool foliage)
    {
        using var fixture = new ResidencyFixture(); using var graphics = new ResidencyDevice();
        fixture.Add("material.residency.leaves", RuntimeAssetType.Material,
            System.Text.Encoding.UTF8.GetBytes("{\"baseColorTexture\":\"texture.residency.color\",\"foliage\":" + (foliage ? "true" : "false") + "}"), ["texture.residency.color"]);
        var catalog = fixture.Catalog();
        using var store = new ResidentAssetStore(graphics, catalog, streaming: new(128 * 1024 * 1024));
        store.PrepareRequiredAssets(TestContext.Current.CancellationToken);
        var material = store.ResolveMaterial("material.residency.leaves");
        var old = material.Entry!.Description.BaseColor;
        long before = store.Streamer!.Shapes;
        AssetId id = AssetId.Parse("texture.residency.color");
        RuntimeTextureData data = RuntimeTextureData.FromPayload(catalog.Read(id).Payload);
        var show = typeof(ResidentAssetStore).GetMethod("ShowTexture", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        show.Invoke(store, [new StreamedTexture(id, data, 0), data, 1]);
        Assert.NotSame(old, material.Entry.Description.BaseColor);
        Assert.True(((ResidencyDevice.Texture)old).Disposed);
        Assert.Equal(before + (foliage ? 1 : 0), store.Streamer.Shapes);
    }

    [Fact]
    public void TerrainAndInstanceFacadesShareResourcesUntilTheirLastOwner()
    {
        using var fixture = new ResidencyFixture(); using var graphics = new ResidencyDevice();
        var catalog = fixture.Catalog();
        var terrain = new RuntimeWorldAssetResources(graphics, catalog);
        var instances = new RuntimeWorldAssetResources(graphics, catalog);
        terrain.PrepareRequiredAssets(CancellationToken.None);
        Assert.True(terrain.TryGetMesh("mesh.residency.main", out var first));
        Assert.True(instances.TryGetMesh("mesh.residency.main", out var second));
        Assert.Same(first.VertexBuffer, second.VertexBuffer);
        Assert.Same(terrain.ResolveMaterial("material.residency.main").BaseColorTexture,
            instances.ResolveMaterial("material.residency.main").BaseColorTexture);
        Assert.Equal(2, instances.Residency.Owners);
        terrain.Dispose();
        Assert.All(graphics.Buffers, b => Assert.False(b.Disposed));
        Assert.All(graphics.Textures, t => Assert.False(t.Disposed));
        instances.Dispose();
        Assert.All(graphics.Buffers, b => Assert.True(b.Disposed));
        Assert.All(graphics.Textures, t => Assert.True(t.Disposed));
        instances.Dispose();
    }

    [Fact]
    public void PreparedTexturePublicationUsesTheExistingDeferredSameQueueUploadContract()
    {
        using var fixture = new ResidencyFixture(); using var graphics = new ResidencyDevice();
        using var resources = new RuntimeWorldAssetResources(graphics,fixture.Catalog());
        resources.PrepareRequiredAssets(CancellationToken.None);
        var texture = resources.ResolveMaterial("material.residency.main").BaseColorTexture;
        Assert.True(texture.Description.DeferUploadWait);
        Assert.Equal(AssetResidencyState.Ready,resources.Residency.State);
    }

    [Fact]
    public void PreparedWarmAccessNeedsNeitherFilesNorAdditionalGpuResourcesOrAllocations()
    {
        using var fixture = new ResidencyFixture(); using var graphics = new ResidencyDevice();
        using var resources = new RuntimeWorldAssetResources(graphics, fixture.Catalog());
        resources.PrepareRequiredAssets(CancellationToken.None);
        Assert.Equal(AssetResidencyState.Ready, resources.Residency.State);
        fixture.DeleteContainers();
        int buffers = graphics.Buffers.Count, textures = graphics.Textures.Count;
        long reads = resources.Residency.ContainerReads;
        for (int i = 0; i < 128; i++) Frame();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1024; i++) Frame();
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
        Assert.Equal(buffers, graphics.Buffers.Count); Assert.Equal(textures, graphics.Textures.Count);
        Assert.Equal(reads, resources.Residency.ContainerReads);
        void Frame() { resources.TryGetMesh("mesh.residency.main", out _); resources.ResolveMaterial("material.residency.main"); }
    }

    [Fact]
    public void ProfileAndDeviceGenerationsNeverShareTextureWrappers()
    {
        using var fixture = new ResidencyFixture(); using var firstDevice = new ResidencyDevice(); using var otherDevice = new ResidencyDevice();
        var catalog = fixture.Catalog();
        using var full = new RuntimeWorldAssetResources(firstDevice,catalog,TextureDetailQuality.Full);
        using var half = new RuntimeWorldAssetResources(firstDevice,catalog,(TextureDetailQuality)1);
        using var other = new RuntimeWorldAssetResources(otherDevice,catalog,TextureDetailQuality.Full);
        var fullTexture = full.ResolveMaterial("material.residency.main").BaseColorTexture;
        var halfTexture = half.ResolveMaterial("material.residency.main").BaseColorTexture;
        Assert.NotSame(fullTexture, halfTexture);
        Assert.Equal(8, fullTexture.Description.Width); Assert.Equal(4, halfTexture.Description.Width);
        Assert.NotSame(fullTexture, other.ResolveMaterial("material.residency.main").BaseColorTexture);
        Assert.Throws<InvalidOperationException>(() => new RuntimeWorldAssetResources(firstDevice,catalog,(TextureDetailQuality)2));
        Assert.False(((ResidencyDevice.Texture)fullTexture).Disposed);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void MissingOrHashDamagedRequiredContainerNeverPublishesReady(bool corrupt)
    {
        using var fixture = new ResidencyFixture(); using var graphics = new ResidencyDevice();
        var catalog = fixture.Catalog();
        string path = Path.Combine(fixture.Root,"mesh.residency.main.flasset");
        if (corrupt) { var bytes = File.ReadAllBytes(path); bytes[^1] ^= 1; File.WriteAllBytes(path,bytes); }
        else File.Delete(path);
        using var resources = new RuntimeWorldAssetResources(graphics,catalog);
        Assert.Equal(AssetResidencyState.Failed, resources.Residency.State);
        Assert.Throws<InvalidDataException>(() => resources.PrepareRequiredAssets(CancellationToken.None));
        Assert.Empty(graphics.Buffers);
    }

    [Fact]
    public void CancelledBoundedLoadingDoesNotPublishPartialReadiness()
    {
        using var fixture = new ResidencyFixture();
        for (int i = 0; i < 40; i++) fixture.AddMaterial("material.residency.extra_"+i);
        var prepared = new PreparedAssetSet(fixture.Catalog());
        Assert.False(prepared.PrepareStep(CancellationToken.None));
        Assert.InRange(prepared.ContainerReads,1,16);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => prepared.PrepareStep(cancel.Token));
        Assert.False(prepared.Complete); Assert.Throws<InvalidOperationException>(prepared.RequireSuccess);
        while (!prepared.PrepareStep(CancellationToken.None)) { }
        prepared.RequireSuccess();
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void WrongTextureUsageOrColorSpaceFailsBeforeGpuPublication(bool wrongUsage)
    {
        using var fixture = new ResidencyFixture(); using var graphics = new ResidencyDevice();
        var record = fixture.Records[0];
        var texture = RuntimeTextureData.FromRgba8(1,1,[0,0,0,255],
            wrongUsage ? RuntimeTextureColorSpace.Linear : RuntimeTextureColorSpace.Srgb,
            wrongUsage ? RuntimeTextureUsage.Normal : RuntimeTextureUsage.Color);
        byte[] payload = texture.ToPayload();
        if (!wrongUsage)
        {
            // Version 3 stores color space after version, width, height and format.
            // Corrupt serialized input: the typed constructor correctly rejects this combination.
            Assert.Equal(3, RuntimeTextureData.CurrentPayloadVersion);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4 * sizeof(int), sizeof(int)),
                (int)RuntimeTextureColorSpace.Linear);
        }
        string path = Path.Combine(fixture.Root,record.RuntimePath);
        RuntimeAssetFile.Write(path,RuntimeAssetType.Texture,[],payload);
        fixture.Records[0] = RuntimeAssetIntegrity.SealRecord(path,record);
        using var resources = new RuntimeWorldAssetResources(graphics,fixture.Catalog());
        Assert.Throws<InvalidDataException>(() => resources.PrepareRequiredAssets(CancellationToken.None));
        Assert.Equal(AssetResidencyState.Failed,resources.Residency.State);
        Assert.Empty(graphics.Buffers);
        Assert.Equal(5,graphics.Textures.Count); // Only the existing explicit fallback textures.
    }

    [Fact]
    public void ExhaustedResidentBudgetNeverEvictsAnAlreadyReferencedTexture()
    {
        using var fixture = new ResidencyFixture(); using var graphics = new ResidencyDevice();
        var original = RuntimeTextureData.FromRgba8(8,8,new byte[256], RuntimeTextureColorSpace.Srgb,RuntimeTextureUsage.Color);
        fixture.Add("texture.residency.other",RuntimeAssetType.Texture,original.ToPayload());
        fixture.Add("material.residency.other",RuntimeAssetType.Material,
            """{"baseColorTexture":"texture.residency.other"}"""u8.ToArray(),["texture.residency.other"]);
        using var store = new ResidentAssetStore(graphics,fixture.Catalog(),TextureDetailQuality.Full,400);
        var pinned = store.ResolveMaterial("material.residency.main").BaseColorTexture;
        Assert.True(store.ResolveMaterial("material.residency.other").UsesDevelopmentFallback);
        Assert.False(((ResidencyDevice.Texture)pinned).Disposed);
        Assert.Same(pinned,store.ResolveMaterial("material.residency.main").BaseColorTexture);
        Assert.Throws<InvalidDataException>(() => store.PrepareRequiredAssets(CancellationToken.None));
        Assert.Equal(AssetResidencyState.Failed,store.State);
        Assert.False(((ResidencyDevice.Texture)pinned).Disposed);
    }

    [Fact]
    public void LastOwnerReleaseAllowsFreshRestartGeneration()
    {
        using var fixture = new ResidencyFixture(); using var graphics = new ResidencyDevice();
        var catalog = fixture.Catalog(); long generation;
        using (var previous = new RuntimeWorldAssetResources(graphics,catalog))
        { previous.PrepareRequiredAssets(CancellationToken.None); generation = previous.Residency.Generation; }
        using var next = new RuntimeWorldAssetResources(graphics,catalog);
        Assert.True(next.Residency.Generation > generation);
        next.PrepareRequiredAssets(CancellationToken.None);
        Assert.Equal(AssetResidencyState.Ready,next.Residency.State);
        Assert.Equal(1,next.Residency.Owners);
    }

    [Fact]
    public void FailedNativeRetirementStillReleasesOtherResourcesAndClosesTheLeaseOnce()
    {
        using var fixture = new ResidencyFixture(); using var graphics = new ResidencyDevice();
        var catalog = fixture.Catalog();
        var resources = new RuntimeWorldAssetResources(graphics,catalog);
        resources.PrepareRequiredAssets(CancellationToken.None);
        graphics.Buffers[0].ThrowOnDispose = true;
        Assert.Throws<InvalidOperationException>(resources.Dispose);
        Assert.All(graphics.Buffers, b => Assert.True(b.Disposed));
        Assert.All(graphics.Textures, t => Assert.True(t.Disposed));
        resources.Dispose();
        using var replacement = new RuntimeWorldAssetResources(graphics,catalog);
        Assert.Equal(1,replacement.Residency.Owners);
    }

    [Fact]
    public void OversizedDeclaredContainerFailsBeforeItsFileIsRead()
    {
        using var fixture = new ResidencyFixture(false);
        fixture.Records[0] = fixture.Records[0] with { RuntimeBytes = PreparedAssetSet.MaximumContainerBytes + 1 };
        var prepared = new PreparedAssetSet(fixture.Catalog());
        while (!prepared.PrepareStep(CancellationToken.None)) { }
        Assert.Throws<InvalidDataException>(prepared.RequireSuccess);
        Assert.Equal(2,prepared.ContainerReads);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ExplicitPreparedPayloadBudgetKeepsTheExactClosureBoundary(int offset)
    {
        using var fixture = new ResidencyFixture();
        var catalog = fixture.Catalog();
        long closure = catalog.AssetIds.Sum(id => catalog.Read(id).Payload.LongLength);
        var prepared = new PreparedAssetSet(catalog, maximumBytes: closure + offset);
        while (!prepared.PrepareStep(TestContext.Current.CancellationToken)) { }
        if (offset == 0)
        {
            prepared.ValidateBindings();
            Assert.Equal(closure, prepared.PayloadBytes);
            Assert.True(prepared.Successful);
        }
        else
        {
            Assert.Throws<InvalidDataException>(prepared.RequireSuccess);
            Assert.False(prepared.Successful);
            Assert.True(prepared.PayloadBytes < closure);
        }
    }

    [Fact]
    public void LastRetirementDropsPreparedCpuPayloadEvenIfTheDisposedStoreIsStillReferenced()
    {
        using var fixture = new ResidencyFixture(); using var graphics = new ResidencyDevice();
        var store = new ResidentAssetStore(graphics,fixture.Catalog());
        store.PrepareRequiredAssets(CancellationToken.None);
        var prepared = store.Prepared;
        Assert.True(prepared.PayloadBytes > 0);
        store.Dispose();
        Assert.Equal(0,prepared.PayloadBytes);
        Assert.Empty(prepared.Meshes); Assert.Empty(prepared.Textures); Assert.Empty(prepared.Materials);
    }

    [Fact]
    public void OwnerThreadGuardPreventsForeignGpuPublication()
    {
        using var fixture = new ResidencyFixture(); using var graphics = new ResidencyDevice();
        using var resources = new RuntimeWorldAssetResources(graphics,fixture.Catalog());
        Exception? failure = null;
        var thread = new Thread(() => failure = Record.Exception(() => resources.ResolveMaterial("material.residency.main")));
        thread.Start(); Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
        Assert.IsType<InvalidOperationException>(failure);
        Assert.Empty(graphics.Buffers);
    }
}
