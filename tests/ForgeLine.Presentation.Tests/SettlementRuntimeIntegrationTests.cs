using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Jobs;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.Tests.WorldSelection;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

[Collection("Native scene output")]
public sealed class SettlementRuntimeIntegrationTests
{
    private static readonly int[] ModelLodLevels = [1, 2], CardLodLevels = [1, 2, 3];
    private static readonly Lazy<RuntimeAssetCatalog> Assets = new(() => RuntimeAssetCatalog.Load(Path.Combine(Root(), "assets/runtime")));

    [Fact]
    public void AllRealSettlementModelsAndTheirLodsKeepEveryUploadedGpuCornerAndOriginalBounds()
    {
        Assert.Equal(163, SettlementCatalog.Models.Count);
        using var stage = new SelectionStage(DirectionalShadowQuality.Disabled);
        LoadEveryModel(stage);
        using var resources = new RuntimeWorldAssetResources(stage.Graphics, Assets.Value);
        resources.PrepareRequiredAssets(CancellationToken.None);
        var copies = new Dictionary<IGraphicsBuffer, byte[]>();
        var vertexOwners = new Dictionary<IGraphicsBuffer, string>();
        int shared = 0, checkedMeshes = 0;
        foreach (SettlementModel model in SettlementCatalog.Models)
        {
            var record = Assets.Value.Get(AssetId.Parse(model.AssetId));
            if (model.Role == SettlementRole.Building)
                Assert.Equal(Math.Max(model.Width, Math.Max(model.Height, model.Depth)) is >= 9000 and < 80_000 ? CardLodLevels : ModelLodLevels, record.Lods.Select(lod => lod.Level).Where(level => level > 0).Order().ToArray());
            foreach (string id in new[] { model.AssetId }.Concat(record.Lods.Select(lod => lod.AssetId)).Distinct())
            {
                RuntimeMeshData source = RuntimeMeshData.FromPayload(Assets.Value.Read(AssetId.Parse(id)).Payload);
                Assert.True(resources.TryGetMesh(id, out RuntimeMeshBuffers mesh));
                Assert.False(mesh.UsesDevelopmentFallback); Assert.True(mesh.HasMaterial);
                if (!vertexOwners.TryAdd(mesh.VertexBuffer, id)) shared++;
                byte[] vertices = Read(mesh.VertexBuffer), indexBytes = Read(mesh.IndexBuffer);
                ReadOnlySpan<uint> indices = MemoryMarshal.Cast<byte, uint>(indexBytes);
                byte[] sourceVertices = MemoryMarshal.AsBytes(source.Vertices.ToArray().AsSpan()).ToArray();
                Assert.Equal(source.Indices.Count, indices.Length); Assert.Equal(0, mesh.FirstIndex);
                Vector3 lowest = new(float.PositiveInfinity), highest = new(float.NegativeInfinity);
                foreach (RuntimeMeshVertex vertex in source.Vertices)
                {
                    var point = new Vector3(vertex.X, vertex.Y, vertex.Z);
                    lowest = Vector3.Min(lowest, point); highest = Vector3.Max(highest, point);
                }
                Assert.Equal(lowest, mesh.Lowest); Assert.Equal(highest, mesh.Highest);
                for (int corner = 0; corner < indices.Length; corner++)
                {
                    ReadOnlySpan<byte> original = sourceVertices.AsSpan(checked((int)source.Indices[corner] * 48), 48);
                    ReadOnlySpan<byte> uploaded = vertices.AsSpan(checked((int)indices[corner] * 48), 48);
                    if (!original.SequenceEqual(uploaded)) Assert.Fail($"GPU/source corner mismatch: {id}, corner {corner}.");
                }
                checkedMeshes++;
            }
        }
        Assert.True(checkedMeshes > SettlementCatalog.Models.Count); Assert.True(shared > 0);
        Assert.Equal(0, resources.MaterialDiagnostics.BindingFailureCount);

        byte[] Read(IGraphicsBuffer buffer)
        {
            if (!copies.TryGetValue(buffer, out byte[]? bytes))
                copies.Add(buffer, bytes = stage.Read<byte>(buffer, checked((int)buffer.Description.SizeInBytes)));
            return bytes;
        }
    }

    [Theory]
    [InlineData(0)] [InlineData(3)]
    public void AllModelsUseTheirProcessorLodsWithParallelAndGpuWorldRows(int helpers)
    {
        using var stage = new SelectionStage(DirectionalShadowQuality.Low);
        LoadEveryModel(stage);
        int models = SettlementCatalog.Models.Count, planted = 12 * models;
        using var workers = new WorkerTeam(helpers);
        using var gpu = new SimpleInstanceRenderer(stage.Graphics, Assets.Value, clusterCulling: false, workers: workers)
            { SelectsOnCard = false, WritesFromTables = true };
        using var reference = stage.CreateReference(Assets.Value);
        var world = World(Enumerable.Range(0, 12).SelectMany(copy => SettlementCatalog.Models.Select((model, index) =>
            Plant((uint)(copy * models + index + 1), model, new(index % 15 * 5, 0, index / 15 * 5)))).ToArray());
        var camera = new RtsCamera(new() { InitialTarget = new(35, 10, 15), InitialDistance = 100, MaximumDistance = 3000 });
        var materials = new Dictionary<int, int>();
        foreach ((float distance, int level) in new[] { (100f, 0), (350f, 1), (1000f, 2) })
        {
            camera.ApplyState(camera.CaptureState() with { Distance = distance });
            var request = new ViewRequest(camera, world, 1, 3);
            List<DrawnRow>[] expected = stage.DrawReference(reference, request), actual = stage.Draw(gpu, request);
            for (int view = 0; view < expected.Length; view++)
                Assert.Equal((0, 0), CardSelectionTests.Compare(expected[view], actual[view], materials, out _));
            Assert.False(gpu.CardSelects); Assert.Equal(0, stage.LastMainIndirectSubmissionCount);
            // Houses right at their own limit show two forms, and far away the large ones are cards.
            Assert.InRange(gpu.LastDiagnostics.RuntimeMeshInstances, planted, planted * 1.05);
            Assert.Equal(0, gpu.LastDiagnostics.FallbackMeshInstances);
            Assert.InRange(level == 0 ? gpu.LastDiagnostics.HighLodInstances : level == 1 ? gpu.LastDiagnostics.Lod1Instances : gpu.LastDiagnostics.Lod2Instances, planted * (level == 2 ? .23 : .87), planted * 1.05);
        }
    }

    [Fact]
    public void RealSettlementVariantsRenderThroughTheCurrentMaterialTable()
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Settlement Kit", 640, 360));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        graphics.ConfigureSceneOutput(new(true, 1, false));
        using var renderer = new SimpleInstanceRenderer(graphics, Assets.Value, clusterCulling: false);
        var models = SettlementCatalog.Models.Where(model => model.Name is "house_cottage" or "house_cottage_b" or "house_cottage_c").ToArray();
        Assert.Equal(3, models.Length);
        var world = World(models.Select((model, index) => Plant((uint)index + 1, model, new((index - 1) * 14, 0, 0))).ToArray());
        var camera = new RtsCamera(new() { InitialTarget = new(0, 4, 0), InitialDistance = 100, MaximumDistance = 2000 });
        string output = Path.Combine(Root(), "artifacts/pr655-conflict-repair/native", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        foreach ((float distance, int level) in new[] { (100f, 0), (350f, 1), (1000f, 2) })
        {
            camera.ApplyState(camera.CaptureState() with { Distance = distance });
            renderer.Prepare(camera, world, new(graphics.Diagnostics.Surface.Width, graphics.Diagnostics.Surface.Height, 1, null, 0, 3));
            byte[] picture = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context => { renderer.Render(context, camera, world, 1, 3); context.BeginPass(GraphicsFramePass.Overlay); });
            renderer.Submit(); renderer.Retire();
            Assert.InRange(renderer.LastDiagnostics.RuntimeMeshInstances, models.Length, models.Length + 1);
            // Every house has limits of its own, so one of them may be a level ahead.
            Assert.InRange(level == 0 ? renderer.LastDiagnostics.HighLodInstances : level == 1 ? renderer.LastDiagnostics.Lod1Instances : renderer.LastDiagnostics.Lod2Instances, models.Length - 1, models.Length + 1);
            Assert.Equal(0, renderer.LastDiagnostics.FallbackMeshInstances);
            Assert.Equal(0, graphics.Diagnostics.Resources.TextureBindingFailureCount);
            Assert.Equal(0, graphics.Diagnostics.Health.SubmissionFaultCount);
            Assert.True(MemoryMarshal.Cast<byte, uint>(picture).ToArray().Distinct().Count() > 2);
            TerrainCaptureImage.WritePng(Path.Combine(output, $"settlement-variants-lod{level}-warp.png"), graphics.Diagnostics.Surface.Width, graphics.Diagnostics.Surface.Height, picture);
        }
    }
    // The desert loads the houses that all climates share and its own.
    private static void LoadEveryModel(SelectionStage stage)
    {
        BiomeLook desert = BiomeLook.For(BiomeProfiles.ToChoice(BiomeProfiles.Desert));
        Assert.All(SettlementCatalog.Models, model => Assert.True(desert.Uses(model.AssetId), model.AssetId));
        stage.Use(desert);
    }
    private static RenderInstance Plant(uint identity, SettlementModel model, Vector3 position) =>
        new(new(identity, 1), new(position, Quaternion.Identity, new Vector3(model.Width, model.Height, model.Depth) / 1000), new(1), RenderMaterialHandle.Default,
            RenderVisibilityMask.World, WorldFeature: new(WorldVisualId.PropCrate, WorldPresentationKind.Prop, default, false))
            { Decoration = new(identity, model.AssetId, 0, 1) { IsSettlement = true } };
    private static RenderWorld World(RenderInstance[] instances) { var snapshots=new PresentationSnapshotBuffer(); snapshots.Publish(new(new(1),TimeSpan.FromMilliseconds(50),instances.Length,instances)); var world=new RenderWorld(); Assert.True(world.Update(snapshots)); return world; }
    private static string Root() { for(var d=new DirectoryInfo(AppContext.BaseDirectory); d is not null; d=d.Parent) if(File.Exists(Path.Combine(d.FullName,"ForgeLine.sln"))) return d.FullName; throw new DirectoryNotFoundException(); }
}
