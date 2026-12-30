using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Graphics.RenderContracts;
using ForgeLine.Jobs;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.Tests.WorldSelection;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;
using FakeDevice = ForgeLine.Presentation.Tests.RenderSubmission.SubmissionGraphics.FakeGraphicsDevice;
using FakeContext = ForgeLine.Presentation.Tests.RenderSubmission.SubmissionGraphics.FakeGraphicsCommandContext;

namespace ForgeLine.Presentation.Tests;

/// <summary>Real compiled forest meshes/materials on WARP and the CPU reference; no physical quality/timing claim.</summary>
[Collection("Instance submission allocations")]
public sealed class ForestRuntimeIntegrationTests
{
    private static readonly Lazy<RuntimeAssetCatalog> Assets = new(() => RuntimeAssetCatalog.Load(Path.Combine(Root(), "assets/runtime")));

    [Fact]
    public void FourRealLodsAndSignedCrossfadesKeepMaterialTableAndRetainedRows()
    {
        using var stage = new SelectionStage(DirectionalShadowQuality.Low);
        using SimpleInstanceRenderer gpu = stage.CreateRenderer(Assets.Value), cpu = stage.CreateReference(Assets.Value);
        RenderInstance plant = Plant(1, Vector3.Zero);
        RenderWorld world = World([plant]);
        var camera = new RtsCamera(new() { InitialTarget = new(0, 6, 0), InitialDistance = 100, MinimumDistance = 1, MaximumDistance = 8000 });
        int[] counts = Enumerable.Range(0, ForestCatalog.Levels).Select(level => RuntimeMeshData.FromPayload(
            Assets.Value.Read(AssetId.Parse(plant.Decoration.MeshAssetId + (level == 0 ? "" : "_lod" + level))).Payload).Indices.Count).ToArray();
        var materials = new Dictionary<int, int>();
        float shift = SceneryDetail.Shift(plant.Decoration.StableId);
        foreach (float size in new[] { 600f, 420f, 250f, 165f, 90f, 58f, 25f })
        {
            float pixels = size * shift;
            SetDiameter(camera, plant, pixels);
            (int level, float share) = SimpleInstanceRenderer.SelectForestLevel(pixels, 1, plant.Decoration.StableId);
            var request = new ViewRequest(camera, world, 1, 2);
            List<DrawnRow>[] expected = stage.DrawReference(cpu, request), actual = stage.Draw(gpu, request);
            Assert.False(gpu.CardSelects); // Decoration stays on the processor; only its rows are computed on the GPU.
            Assert.Equal(0, stage.LastMainIndirectSubmissionCount);
            for (int view = 0; view < expected.Length - 1; view++)
                Assert.Equal((0, 0), CardSelectionTests.Compare(expected[view], actual[view], materials, out _));
            List<DrawnRow> main = actual[^2];
            Assert.Equal(share > 0 ? 2 : 1, main.Count);
            Assert.Contains(main, row => row.IndexCount == counts[level]);
            Assert.All(main, row => Assert.True(BitConverter.SingleToInt32Bits(row.Words[20]) > 0));
            if (share > 0)
            {
                Assert.Contains(main, row => row.IndexCount == counts[level + 1]);
                Assert.Contains(main, row => row.Words[19] > 2 && row.Words[19] < 3);
                Assert.Contains(main, row => row.Words[19] < 0 && row.Words[19] > -1);
            }
            Assert.All(actual[..^2].SelectMany(rows => rows), row => Assert.Equal(counts[Math.Max(level, 2)], row.IndexCount));
        }
        Assert.Equal(0, stage.Graphics.Diagnostics.Resources.TextureBindingFailureCount);
        Assert.Equal(0, stage.Graphics.Diagnostics.Health.SubmissionFaultCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void ForestBlocksResolveResourcesWithoutPerRootWarmAllocations(int helpers)
    {
        using var team = new WorkerTeam(helpers);
        using var graphics = new FakeDevice();
        using var renderer = new SimpleInstanceRenderer(graphics, Assets.Value, clusterCulling: false, workers: team);
        var camera = new RtsCamera(new() { InitialDistance = 3000, MaximumDistance = 8000 });
        RenderWorld world = World(Enumerable.Range(1, 1280).Select(index => Plant((uint)index, new(index % 32, 0, index / 32))).ToArray());
        var context = new FakeContext();
        for (int frame = 0; frame < 32; frame++) Frame();
        long before = GC.GetTotalAllocatedBytes(precise: true);
        for (int frame = 0; frame < 8; frame++) Frame();
        Assert.InRange((GC.GetTotalAllocatedBytes(precise: true) - before) / 8, 0, 4096);
        Assert.Equal(1280, renderer.LastDiagnostics.RuntimeMeshInstances);
        Assert.Equal(0, renderer.LastDiagnostics.FallbackMeshInstances);
        Assert.Equal(0, renderer.MaterialDiagnostics.BindingFailureCount);

        void Frame()
        {
            renderer.Prepare(camera, world, new(1600, 900, 1, null, 1024, 2));
            renderer.Render(context, camera, world, 1, 2);
            renderer.Submit(); renderer.Retire();
        }
    }

    [Fact]
    public void RealLeafAtlasCutsOutOpaquePixelsAndComplementaryCoverage()
    {
        const int width = 320, height = 240;
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Forest Integration", width, height));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        using var assets = new RuntimeWorldAssetResources(graphics, Assets.Value);
        assets.PrepareRequiredAssets(CancellationToken.None);
        RuntimeMaterialResources leaves = assets.ResolveMaterial(ForestCatalog.SummerMaterialId);
        RuntimeMaterialResources ordinary = assets.ResolveMaterial(WorldPresentationCatalog.Get(WorldVisualId.PropCrate).MaterialAssetId);
        Assert.True(leaves.Foliage && leaves.TableIndex > 0);
        Assert.False(ordinary.Foliage);
        Assert.NotEqual(leaves.TableIndex, ordinary.TableIndex);
        using var foliage = FoliageMaterialPipeline.Create(graphics, new());
        using var ordinaryPipeline = InstanceMaterialPipeline.CreateTexturedPipeline(graphics, new());
        using var solid = graphics.CreateGraphicsPipeline(ordinaryPipeline.Description with { CullMode = GraphicsCullMode.None });
        Assert.True(foliage.Description.MaterialTable && solid.Description.MaterialTable);
        Assert.Equal(0, foliage.Description.PixelTextureCount);
        Assert.Equal(GraphicsCullMode.None, foliage.Description.CullMode);
        RuntimeMeshVertex[] vertices = [new(-1,-1,.5f,0,0,1,0,1,1,0,0,1), new(1,-1,.5f,0,0,1,1,1,1,0,0,1),
            new(-1,1,.5f,0,0,1,0,0,1,0,0,1), new(1,1,.5f,0,0,1,1,0,1,0,0,1)];
        uint[] indices = [0,2,1,1,2,3];
        using var vertex = graphics.CreateInitializedStaticBuffer(new((ulong)(vertices.Length * 48), StaticGraphicsBufferUsage.Vertex), MemoryMarshal.AsBytes(vertices.AsSpan()));
        using var index = graphics.CreateInitializedStaticBuffer(new((ulong)(indices.Length * 4), StaticGraphicsBufferUsage.Index), MemoryMarshal.AsBytes(indices.AsSpan()));
        using var instances = graphics.CreateBuffer(new(224, GraphicsBufferMemory.Upload));
        byte[] empty = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, static _ => { });
        byte[] full = Capture([1]);
        byte[] split = Capture([.5f, -.5f]);
        Assert.Equal(full, split);
        int clear = 0, filled = 0;
        for (int pixel = 0; pixel < width * height; pixel++)
        {
            Assert.Equal(255, full[pixel * 4 + 3]);
            if (full.AsSpan(pixel * 4, 4).SequenceEqual(empty.AsSpan(pixel * 4, 4))) clear++; else filled++;
        }
        Assert.InRange(clear, width * height / 20, width * height * 19 / 20);
        Assert.True(filled > width * height / 20);
        byte[] mixed = Capture([1], mixed: true);
        Assert.NotEqual(full, mixed);
        Assert.Equal(0, graphics.Diagnostics.Resources.TextureBindingFailureCount);
        string output = Path.Combine(Root(), "artifacts/pr647-conflict-repair/native");
        Directory.CreateDirectory(output);
        TerrainCaptureImage.WritePng(Path.Combine(output, "foliage-atlas-warp.png"), width, height, full);

        // A separate real-model frame covers renderer pipeline choice and its alpha-tested shadow binding.
        graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Low));
        using var renderer = new SimpleInstanceRenderer(graphics, Assets.Value);
        var camera = new RtsCamera(new() { InitialTarget = new(0, 6, 0), InitialDistance = 45 });
        RenderWorld world = World([Plant(1, Vector3.Zero)]);
        GraphicsDirectionalShadowFrame shadow = DirectionalShadowProjection.Create(camera, width, height, SceneLightingSettings.Default, graphics.DirectionalShadows)[0];
        renderer.Prepare(camera, world, new(width, height, 1, shadow, 1024, 2));
        byte[] picture = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
        {
            context.BeginPass(GraphicsFramePass.World);
            context.BeginDirectionalShadowPass(shadow);
            renderer.RenderShadow(context, camera, world, 1, shadow, 1024, 256, 2);
            context.EndDirectionalShadowPass();
            renderer.Render(context, camera, world, 1, 2);
            context.BeginPass(GraphicsFramePass.Overlay);
        });
        renderer.Submit(); renderer.Retire();
        Assert.True(renderer.LastDiagnostics.RuntimeMeshInstances > 0);
        Assert.Equal(0, renderer.LastDiagnostics.FallbackMeshInstances);
        Assert.True(renderer.LastShadowDiagnostics.RuntimeMeshInstances > 0);
        Assert.Equal(0, graphics.Diagnostics.Resources.TextureBindingFailureCount);
        TerrainCaptureImage.WritePng(Path.Combine(output, "forest-main-shadow-warp.png"), width, height, picture);

        byte[] Capture(float[] shares, bool mixed = false)
        {
            for (int draw = 0; draw < shares.Length; draw++)
            {
                var row = new ForestRow(Matrix4x4.Identity, new(1, 1, 1, shares[draw]), new(BitConverter.Int32BitsToSingle(leaves.TableIndex), 0, 0, 0), default);
                instances.SetData<ForestRow>(new[] { row }, draw * 112);
            }
            if (mixed)
            {
                var row = new ForestRow(Matrix4x4.CreateScale(.5f, 1, 1) * Matrix4x4.CreateTranslation(.5f, 0, 0), Vector4.One,
                    new(BitConverter.Int32BitsToSingle(ordinary.TableIndex), 0, 0, 0), default);
                instances.SetData<ForestRow>(new[] { row }, 112);
            }
            return graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                context.BeginPass(GraphicsFramePass.World);
                Span<float> constants = stackalloc float[36];
                for (int component = 0; component < 16; component++) constants[component] = Matrix4x4.Identity[component / 4, component % 4];
                SceneLightingSettings.Default.WriteShaderConstants(constants[16..]);
                constants[34] = 2;
                context.SetVertexBuffer(vertex, 48);
                context.SetIndexBuffer(index, GraphicsIndexFormat.ThirtyTwoBit);
                for (int draw = 0; draw < shares.Length; draw++)
                {
                    context.SetPipeline(foliage); context.SetVertexConstants(constants);
                    context.SetVertexBuffer(instances, 112, draw * 112, inputSlot: 1);
                    context.DrawIndexedInstanced(6, 1);
                }
                if (mixed)
                {
                    context.SetPipeline(solid); context.SetVertexConstants(constants);
                    context.SetVertexBuffer(instances, 112, 112, inputSlot: 1);
                    context.DrawIndexedInstanced(6, 1);
                }
                context.BeginPass(GraphicsFramePass.Overlay);
            });
        }
    }

    private static RenderInstance Plant(uint index, Vector3 position)
    {
        ForestModel model = ForestCatalog.Get("oak_a");
        return new(new(index, 1), new(position, Quaternion.Identity, ForestPalette.Size(model, 12)), new(1), RenderMaterialHandle.Default,
            RenderVisibilityMask.World, WorldFeature: new(WorldVisualId.VegetationBroadleaf, WorldPresentationKind.Vegetation, default, false))
        { Decoration = new(index, model.AssetId, ForestPalette.PivotHeight(model), 1) };
    }

    private static RenderWorld World(RenderInstance[] instances)
    {
        var snapshots = new PresentationSnapshotBuffer();
        snapshots.Publish(new(new SimulationTick(1), TimeSpan.FromMilliseconds(50), instances.Length, instances));
        var world = new RenderWorld(); Assert.True(world.Update(snapshots)); return world;
    }

    private static void SetDiameter(RtsCamera camera, RenderInstance plant, float pixels)
    {
        float low = 1, high = 8000;
        for (int step = 0; step < 32; step++)
        {
            float distance = (low + high) / 2;
            camera.ApplyState(camera.CaptureState() with { Distance = distance });
            float size = ScreenSpaceLod.ProjectedDiameter(plant.Transform.Position, PresentationBounds.ResolveLocalHalfExtents(plant).Length(),
                camera.GetMatrices(SelectionStage.Width, SelectionStage.Height), SelectionStage.Height);
            if (size > pixels) low = distance; else high = distance;
        }
    }

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "ForgeLine.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException();
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ForestRow(Matrix4x4 World, Vector4 Color, Vector4 Material, Vector4 Light);
}
