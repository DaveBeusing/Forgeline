using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.Presentation.SurfaceMarks;
using ForgeLine.Presentation.Tests.AssetResidency;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests.SurfaceMarks;

[Collection("Native scene output")]
public sealed class SurfaceMarkTests
{
    private const int Width = 320, Height = 200;

    [Fact]
    public void MarksAndTracksContinueAcrossTheBorderOfTwoTextures()
    {
        GraphicsSurfaceMark crater = new(new(256, 0, 100), 6, Vector3.UnitY, 6, 0, .7f, 1, 0);
        GroundTrack track = GroundTrack.Create(new(250, 30), new(12, 3), 1.2f, UnitIds.MainBattleTank);
        GroundMarkPainter left = new(0, 0, new(.3f, .8f, .2f)), right = new(1, 0, new(.3f, .8f, .2f));
        foreach (GroundMarkPainter painter in (GroundMarkPainter[])[left, right]) { painter.Paint(crater); painter.Paint(track, default, 1, true); }
        Assert.True(left.At(new(255.9f, 100)).Cover > .8f);
        Assert.True(right.At(new(256.1f, 100)).Cover > .8f);
        Assert.InRange(left.At(new(255.9f, 100)).Shade - right.At(new(256.1f, 100)).Shade, -.25f, .25f);
        Vector2 side = Vector2.Normalize(new(-3, 12)) * 1.2f, middle = new Vector2(250, 30) + new Vector2(12, 3) / 2;
        Assert.True(left.At(middle + side - new Vector2(.6f, .15f)).Cover > .2f);
        Assert.True(right.At(middle - side + new Vector2(.6f, .15f)).Cover > .2f);
        // Between the two tracks the ground stays clean.
        Assert.True(left.At(new(253, 30.75f)).Cover < .05f);
    }

    [Fact]
    public void PackedBlocksKeepEveryValueToWithinAStep()
    {
        var random = new Random(4);
        var pixels = new byte[16];
        var block = new byte[8];
        for (int i = 0; i < 200; i++)
        {
            int low = random.Next(200), range = random.Next(256 - low);
            for (int k = 0; k < 16; k++) pixels[k] = (byte)(low + random.Next(range + 1));
            GroundMarkPainter.Encode(pixels, 0, 4, block);
            ulong steps = 0;
            for (int k = 0; k < 6; k++) steps |= (ulong)block[2 + k] << k * 8;
            for (int k = 0; k < 16; k++)
            {
                int step = (int)(steps >> k * 3 & 7);
                float value = step == 0 ? block[0] : step == 1 ? block[1] : (block[0] * (8 - step) + block[1] * (step - 1)) / 7f;
                Assert.Equal(pixels[k], value, (block[0] - block[1]) / 14f + .51f);
            }
        }
    }

    [Fact]
    public void MarksChangeTheGroundAndWallsButNotUnits()
    {
        using var scene = new Scene(chunkRadius: 1, distance: 24);
        var field = new GroundMarkField();
        field.Add(new(GroundMarkKind.Burnt, scene.Ground(0, 0), Vector3.UnitY, 14, 1));
        GroundMarkSnapshot marks = field.Capture();
        byte[] empty = scene.Capture(GroundMarkSnapshot.Empty);
        Assert.Equal(0, scene.LastMarks.Textures);
        byte[] burnt = scene.Capture(marks);
        Assert.Equal(empty, scene.Capture(GroundMarkSnapshot.Empty));
        int center = Pixel(Width / 2, Height / 2), corner = Pixel(3, 3);
        Assert.True(Light(burnt, center) < Light(empty, center) * .8f, $"{Light(burnt, center)} of {Light(empty, center)}");
        Assert.Equal(empty[corner..(corner + 4)], burnt[corner..(corner + 4)]);
        // The same picture twice: nothing depends on the painters that work beside the frame.
        Assert.Equal(burnt, scene.Capture(marks));

        // The same box, once as a building and once as a vehicle.
        var box = new RenderInstance(new EntityId(1, 1), new(scene.Ground(0, 0) + new Vector3(0, 3, 0), Quaternion.Identity, new(6, 6, 6)), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World,
            BuildingFeature: new(BuildingIds.StorageDepot, BuildingPresentationState.Operational));
        var vehicle = box with { BuildingFeature = default, UnitFeature = new(UnitIds.MainBattleTank, UnitPresentationDamageState.Intact) };
        (byte[] clean, byte[] sooty) = (scene.Capture(GroundMarkSnapshot.Empty, box), scene.Capture(marks, box));
        (byte[] parked, byte[] driven) = (scene.Capture(GroundMarkSnapshot.Empty, vehicle), scene.Capture(marks, vehicle));
        int[] wall = [.. Pixels(0).Where(at => Different(clean, empty, at) > 12)], hull = [.. Pixels(0).Where(at => Different(parked, empty, at) > 12)];
        Assert.True(wall.Length > 100 && hull.Length > 100, $"{wall.Length} and {hull.Length} pixels");
        Assert.True(wall.Count(at => Light(sooty, at) < Light(clean, at) - 6) > wall.Length / 4);
        // Shadows on the ground also differ from the empty picture, so only the pixels in the middle of the box count.
        int[] middle = [.. hull.Where(at => Math.Abs(at / 4 % Width - Width / 2) < 5 && Math.Abs(at / 4 / Width - Height / 2) < 5)];
        Assert.True(middle.Length > 40);
        Assert.All(middle, at => Assert.InRange(Different(driven, parked, at), 0, 2));
    }

    [Theory]
    [InlineData(30)]
    [InlineData(150)]
    public void HolesInTheDeckOfABuildingShowFromAnyDistanceUntilTheyAreGone(float distance)
    {
        using var scene = new Scene(chunkRadius: 1, distance);
        var deck = new RenderInstance(new EntityId(1, 1), new(scene.Ground(0, 0) + new Vector3(0, 1, 0), Quaternion.Identity, new(40, 6, 40)), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World,
            BuildingFeature: new(BuildingIds.StorageDepot, BuildingPresentationState.Operational));
        GroundMark hole = new(GroundMarkKind.Crater, scene.Ground(0, 0) + new Vector3(0, 4.04f, 0), Vector3.UnitY, 5, .95f);
        GroundMarkSnapshot holes = new([new(GroundMarkChunk.OnBuildings, GroundMarkChunk.OnBuildings, [hole])], 1);
        byte[] whole = scene.Capture(GroundMarkSnapshot.Empty, deck), hit = scene.Capture(holes, deck);
        Assert.Equal((1, 0), (scene.LastMarks.Sharp, scene.LastMarks.Textures));
        int[] changed = [.. Pixels(0).Where(at => Different(whole, hit, at) > 40)];
        Assert.True(changed.Length > (distance < 100 ? 2_000 : 60), $"{changed.Length} pixels");
        // The burnt middle is much darker than the deck, not just dirty.
        Assert.Contains(changed, at => Light(hit, at) < Light(whole, at) * .7f);
        // The same mark on the ground would only leave dirt on a building.
        scene.Capture(new([new(0, 0, [hole])], 1), deck);
        Assert.True(scene.LastMarks.Textures > 0);
    }

    [Fact]
    public void FilledHolesDisappearFromTheDeck()
    {
        using var scene = new Scene(chunkRadius: 1, distance: 30);
        using var ground = new TerrainRenderer(scene.Graphics, DevelopmentTerrainFactory.CreateRepresentativeWorld(chunkRadius: 1));
        var frame = new GraphicsSurfaceMarks();
        var camera = new RtsCamera(new() { InitialTarget = scene.Ground(0, 0), InitialDistance = 30 });
        GroundMark hole = new(GroundMarkKind.Crater, scene.Ground(0, 0), Vector3.UnitY, 5, .95f);
        Fill(new([new(GroundMarkChunk.OnBuildings, GroundMarkChunk.OnBuildings, [hole])], 1));
        Assert.Equal(1, frame.Count);
        Fill(GroundMarkSnapshot.Empty);
        Assert.Equal(0, frame.Count);

        void Fill(GroundMarkSnapshot marks)
        {
            ground.Marks!.Observe(new PresentationSnapshot(new SimulationTick(1), TimeSpan.FromMilliseconds(50), 0, []) { GroundMarks = marks });
            ground.Marks.Fill(frame, camera, Width, Height);
        }
    }

    [Fact]
    public void TracksShowOnTheGroundAndStayOutOfTheParticles()
    {
        using var scene = new Scene(chunkRadius: 1);
        var tracks = new GroundTrackField();
        for (int lane = -6; lane <= 6; lane++)
            for (int x = -40; x < 40; x += 4) tracks.Add(new(x, lane * 1.4f), new(x + 4, lane * 1.4f), 1.2f, UnitIds.MainBattleTank);
        byte[] empty = scene.Capture(GroundMarkSnapshot.Empty), driven = scene.Capture(GroundMarkSnapshot.Empty with { Tracks = tracks.Capture() });
        Assert.Equal((tracks.Count, 4, 0), (scene.LastMarks.Tracks, scene.LastMarks.Textures, scene.LastMarks.Sharp));
        Assert.True(Pixels(0).Count(at => Different(empty, driven, at) > 6) > 500);
    }

    [Theory]
    [InlineData(40)]
    [InlineData(1_800)]
    public void TenThousandMarksStayInsideTheFixedLimits(float distance)
    {
        using var scene = new Scene(chunkRadius: 4, distance);
        var field = new GroundMarkField();
        for (int z = 0; z < 100; z++)
            for (int x = 0; x < 100; x++)
                field.Add(new((x + z) % 3 == 0 ? GroundMarkKind.Crater : GroundMarkKind.Scorch, scene.Ground(x * 18 - 900, z * 18 - 900), Vector3.UnitY, 3 + (x * 7 + z) % 4, .9f));
        GroundMarkSnapshot marks = field.Capture();
        Assert.Equal(10_000, marks.Count);
        scene.Capture(marks);
        SurfaceMarkDiagnostics shown = scene.LastMarks;
        Assert.Equal(10_000, shown.Marks);
        Assert.InRange(shown.Textures, 1, Scene.MarkTextures);
        Assert.InRange(shown.Sharp, 0, GraphicsSurfaceMarks.MaximumMarks);
        // This small picture needs sharp marks only very close to the camera.
        Assert.Equal(distance < 1_000, shown.Sharp > 0);
        Assert.Equal(shown.Sharp, scene.Graphics.Diagnostics.LocalLights.SubmittedMarks);
    }

    private static int Pixel(int x, int y) => (y * Width + x) * 4;
    private static IEnumerable<int> Pixels(int border) => from y in Enumerable.Range(border, Height - 2 * border) from x in Enumerable.Range(border, Width - 2 * border) select Pixel(x, y);
    private static int Light(byte[] picture, int at) => picture[at] + picture[at + 1] + picture[at + 2];
    private static int Different(byte[] one, byte[] other, int at) => Math.Abs(one[at] - other[at]) + Math.Abs(one[at + 1] - other[at + 1]) + Math.Abs(one[at + 2] - other[at + 2]);

    private sealed class Scene : IDisposable
    {
        internal const int MarkTextures = 32;
        private readonly WindowsPlatform _platform = new();
        private readonly IWindow _window;
        private readonly TerrainWorld _terrain;
        private readonly RtsCamera _camera;
        private readonly ResidencyFixture _assets = new(sealedManifest: false);

        internal Scene(int chunkRadius, float distance = 60)
        {
            _window = _platform.CreateWindow(new WindowConfiguration("FORGELINE Surface Marks", Width, Height));
            Graphics = GraphicsDeviceFactory.CreateForWindow(_window, new GraphicsConfiguration { EnableDebugLayer = false, EnableVSync = false, ForceSoftwareAdapter = true });
            Graphics.ConfigureSceneOutput(new(true, 1.15f, true));
            Graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Low));
            Graphics.ConfigureLocalLights(new(48) { Marks = GraphicsSurfaceMarks.MaximumMarks, MarkTextures = MarkTextures });
            Assert.True(UnitPresentationCatalog.TryGet(UnitIds.MainBattleTank, out UnitPresentationDefinition? tank));
            foreach (string mesh in (string[])[tank.MeshAssetId, tank.Lod1AssetId, tank.Lod2AssetId, BuildingPresentationCatalog.Get(BuildingIds.StorageDepot).MeshAssetId])
                _assets.Add(mesh, RuntimeAssetType.Mesh, Box().ToPayload(), ["material.test.white"]);
            byte[] white = [.. Enumerable.Repeat((byte)255, 64)];
            _assets.Add("texture.test.white", RuntimeAssetType.Texture, new RuntimeTextureData(4, 4, RuntimeTextureFormat.Rgba8Unorm, RuntimeTextureColorSpace.Srgb, RuntimeTextureUsage.Color, [new(4, 4, 16, white)]).ToPayload());
            foreach (string material in (string[])[BuildingPresentationCatalog.StructuralMaterialAssetId, tank.MaterialAssetId, "material.test.white"])
                _assets.Add(material, RuntimeAssetType.Material, """{"baseColorTexture":"texture.test.white","metallicFactor":0,"roughnessFactor":1}"""u8.ToArray(), ["texture.test.white"]);
            _terrain = DevelopmentTerrainFactory.CreateRepresentativeWorld(chunkRadius: chunkRadius);
            _camera = new(new() { InitialTarget = Ground(0, 0), InitialDistance = distance, MaximumDistance = 2_000 });
        }

        internal IGraphicsDevice Graphics { get; }
        internal SurfaceMarkDiagnostics LastMarks { get; private set; }

        internal Vector3 Ground(float x, float z) => new(x, _terrain.TrySampleHeight(x, z, out float height) ? height : 0, z);

        internal byte[] Capture(GroundMarkSnapshot marks, params RenderInstance[] instances)
        {
            Graphics.WaitForIdle();
            SceneLightingSettings lighting = SceneLightingSettings.Default;
            using var ground = new TerrainRenderer(Graphics, _terrain, lighting: lighting) { DebugChunksEnabled = false };
            using var objects = new SimpleInstanceRenderer(Graphics, _assets.Catalog(), lighting);
            var lights = new LocalLightRenderer(Graphics, lighting) { Steady = true };
            var snapshot = new PresentationSnapshot(new SimulationTick(100), TimeSpan.FromMilliseconds(50), instances.Length, instances) { GroundMarks = marks };
            var buffer = new PresentationSnapshotBuffer();
            buffer.Publish(snapshot);
            var world = new RenderWorld();
            world.Update(buffer);
            ground.ObserveAll([snapshot]);
            ground.Prepare(_camera, Width, Height);
            var shadow = DirectionalShadowProjection.Create(_camera.CaptureState(), lighting, Graphics.DirectionalShadows)[0];
            byte[] picture = Graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                context.BeginDirectionalShadowPass(shadow);
                context.EndDirectionalShadowPass();
                lights.Render(context, world, _camera, 0, 0, ground);
                ground.Render(context, _camera);
                objects.Render(context, _camera, world, 1);
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            LastMarks = ground.MarkDiagnostics;
            return picture;
        }

        // One meter wide, around its middle.
        private static RuntimeMeshData Box()
        {
            var vertices = new List<RuntimeMeshVertex>();
            var indices = new List<uint>();
            foreach (Vector3 normal in (Vector3[])[Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ])
            {
                Vector3 right = normal.Y != 0 ? Vector3.UnitX : Vector3.Cross(Vector3.UnitY, normal), up = Vector3.Cross(normal, right);
                uint first = (uint)vertices.Count;
                for (int i = 0; i < 4; i++)
                {
                    Vector3 place = (normal + right * (i is 1 or 2 ? 1 : -1) + up * (i > 1 ? 1 : -1)) / 2;
                    vertices.Add(new(place.X, place.Y, place.Z, normal.X, normal.Y, normal.Z, i is 1 or 2 ? 1 : 0, i > 1 ? 1 : 0, right.X, right.Y, right.Z, 1));
                }
                indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
            }
            return new(RuntimeMeshAttributes.Normal | RuntimeMeshAttributes.Uv0 | RuntimeMeshAttributes.Tangent, [.. vertices], [.. indices], ["material.test.white"], [new(0, indices.Count, 0)]);
        }

        public void Dispose() { _assets.Dispose(); Graphics.Dispose(); _window.Dispose(); _platform.Dispose(); }
    }
}
