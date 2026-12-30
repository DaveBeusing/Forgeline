using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.Tests.WorldSelection;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests.EffectSubmission;

/// <summary>Large smoke is drawn at half resolution. Nobody may see it at the edges of houses and vehicles.</summary>
[Collection("Native scene output")]
public sealed class SmokeResolutionTests
{
    private const int Width = 960, Height = 540;

    [Theory]
    [InlineData(45, ParticleQuality.High)]
    [InlineData(60, ParticleQuality.High)]
    public void HalfResolutionLooksLikeFullResolutionAroundHouses(float distance, ParticleQuality quality)
    {
        using var stage = new Stage(quality);
        byte[] clear = stage.Draw(distance, null, out _), full = stage.Draw(distance, false, out _), half = stage.Draw(distance, true, out bool halved);
        Stage.Save($"houses-{distance}-{quality}", clear, full, half);
        Assert.True(halved);
        int covered = 0, wrong = 0;
        double fullSum = 0, halfSum = 0;
        for (int i = 0; i < clear.Length; i += 4)
        {
            float a = Distance(full, clear, i), b = Distance(half, clear, i), apart = Distance(full, half, i);
            fullSum += a; halfSum += b;
            if (a > 6 || b > 6) covered++;
            if (apart > 24) wrong++;
        }
        string report = $"covered {covered}, wrong {wrong}, strength {halfSum / fullSum:F3}";
        TestContext.Current.TestOutputHelper?.WriteLine(report);
        Assert.True(covered > 10_000, report);
        Assert.InRange(halfSum / fullSum, .97, 1.03);
        // A border around a house would be hundreds of pixels long.
        Assert.True(wrong <= covered / 500, report);
    }

    [Theory]
    [InlineData("one", 1, false, 45, .1)]
    [InlineData("hit", 1, true, 60, .1)]
    [InlineData("inside", 20, false, 14, .1)]
    [InlineData("barrage", 20, true, 90, .2)]
    public void EveryQualityShowsTheSameAmountOfSmoke(string name, int count, bool explosions, float distance, double difference)
    {
        RenderInstance[] sources = [.. Enumerable.Range(0, count).Select(i =>
        {
            Vector3 place = count == 1 ? new(0, 1, 4) : new(i % 5 * 8 - 16, explosions ? 1 : 0, i / 5 * 8 - 12);
            return explosions ? ParticleEffectSubmissionTests.Effect((uint)i + 100, VfxEffectKind.ExplosionBuilding, false, Stage.Center + place) : Stage.Wall((uint)i + 100, place);
        })];
        double[] strengths = new double[2];
        float[][] tiles = new float[2][];
        foreach (ParticleQuality quality in (ParticleQuality[])[ParticleQuality.Low, ParticleQuality.Ultra])
        {
            using var stage = new Stage(quality, sources);
            byte[] clear = stage.Draw(distance, null, out _), picture = stage.Draw(distance, true, out _);
            Stage.Save($"amount-{name}-{quality}", clear, picture);
            int at = quality == ParticleQuality.Low ? 0 : 1;
            tiles[at] = Tiles(picture);
            for (int i = 0; i < clear.Length; i += 4) strengths[at] += Distance(clear, picture, i);
            Assert.Equal(0, stage.Last.SuppressedEffects);
            Assert.InRange(stage.Last.ScreenCoverage, 0, new ParticleSettings(quality).MaximumScreenCoverage + new ParticleSettings(quality).MaximumSmokeCoverage);
        }
        float apart = tiles[0].Zip(tiles[1], static (a, b) => MathF.Abs(a - b)).Average();
        string report = $"Low against Ultra {strengths[0] / strengths[1]:F3}, brightness of a tile apart {apart:F2}";
        TestContext.Current.TestOutputHelper?.WriteLine(report);
        Assert.True(Math.Abs(strengths[0] / strengths[1] - 1) <= difference, report);
    }

    private static float[] Tiles(byte[] picture)
    {
        const int Size = 60;
        var tiles = new float[Width / Size * (Height / Size)];
        for (int y = 0; y < Height; y++) for (int x = 0; x < Width; x++) tiles[y / Size * (Width / Size) + x / Size] += picture[(y * Width + x) * 4 + 1] / (float)(Size * Size);
        return tiles;
    }

    private static float Distance(byte[] a, byte[] b, int i) =>
        Math.Max(Math.Abs(a[i] - b[i]), Math.Max(Math.Abs(a[i + 1] - b[i + 1]), Math.Abs(a[i + 2] - b[i + 2])));

    private sealed class Stage : IDisposable
    {
        private readonly WindowsPlatform _platform = new();
        private readonly ForgeLine.Platform.IWindow _window;
        private readonly IGraphicsDevice _graphics;
        private readonly TerrainRenderer _terrain;
        private readonly SimpleInstanceRenderer _objects;
        private readonly RuntimeAssetCatalog _catalog = CardSelectionTests.Assets.Value;
        private readonly RenderWorld _houses, _smoke;
        private readonly ParticleQuality _quality;
        internal static readonly Vector3 Center = new(128, 0, 128);

        internal Stage(ParticleQuality quality, RenderInstance[]? smoke = null)
        {
            _quality = quality;
            _window = _platform.CreateWindow(new("FORGELINE Smoke Resolution", Width, Height));
            _graphics = GraphicsDeviceFactory.CreateForWindow(_window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = true });
            _graphics.Resize(Width, Height);
            _graphics.RenderFrame(GraphicsColor.ForgeLineClear, static _ => { });
            _graphics.ConfigureSceneOutput(new(true, 1.15f, true));
            _graphics.ConfigureParticleDepth(true);
            ((D3D12GraphicsDevice)_graphics).HalvesSmokeInCaptures = true;
            _terrain = new(_graphics, TerrainResidency.TerrainTestWorlds.Flat(0)) { DebugChunksEnabled = false };
            _objects = new(_graphics, _catalog) { ScenerySelectsOnCard = false };
            _houses = World([House(1, new(-9, 0, -6)), House(2, new(10, 0, 3)), House(3, new(-2, 0, 16)), House(4, new(24, 0, -14))]);
            _smoke = ParticleEffectSubmissionTests.World(smoke ?? [Wall(100, new(-4, 0, 4)), Wall(101, new(12, 0, -6)),
                ParticleEffectSubmissionTests.Effect(102, VfxEffectKind.PersistentHeavySmoke, true, Center + new Vector3(2, 1, 9)),
                ParticleEffectSubmissionTests.Effect(103, VfxEffectKind.PersistentHeavySmoke, true, Center + new Vector3(-12, 1, 6))]);
        }

        internal byte[] Draw(float distance, bool? half, out bool halved)
        {
            var camera = new RtsCamera(new() { InitialTarget = Center + Vector3.UnitY * 4, InitialDistance = distance, MinimumDistance = 1, InitialPitchRadians = -.6f });
            using var particles = new ParticleVfxRenderer(_graphics, _catalog, new(_quality)) { HalvesSmoke = half };
            particles.Clouds!.OnCard = true;
            for (int i = 0; i < 24; i++) particles.Prepare(_smoke, camera, Width, Height, .1);
            _terrain.Prepare(camera, Width, Height);
            _objects.Prepare(camera, _houses, new(Width, Height, 1, null, 1024, 0));
            byte[] picture = _graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                _terrain.Render(context, camera);
                _objects.Render(context, camera, _houses, 1, 0);
                if (half is not null) particles.Render(context, camera);
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            _objects.Submit(); _objects.Retire();
            halved = particles.DrawsSmokeSmall;
            TestContext.Current.TestOutputHelper?.WriteLine($"{half}: {particles.Diagnostics}");
            Last = particles.Diagnostics;
            // Without the debug layer of the system, both stay zero.
            Assert.Equal((0, 0), ((int)_graphics.Diagnostics.Debug.ErrorCount, (int)_graphics.Diagnostics.Debug.WarningCount));
            return picture;
        }

        internal ParticleVfxDiagnostics Last { get; private set; }

        internal static void Save(string name, params byte[][] pictures)
        {
            string output = Path.Combine(AppContext.BaseDirectory, "smoke-resolution");
            Directory.CreateDirectory(output);
            for (int i = 0; i < pictures.Length; i++) TerrainCaptureImage.WritePng(Path.Combine(output, $"{name}-{i}.png"), Width, Height, pictures[i]);
        }

        internal static RenderInstance Wall(uint id, Vector3 place) =>
            ParticleEffectSubmissionTests.Effect(id, VfxEffectKind.SmokeScreen, true, Center + place) with { Transform = new(Center + place, Quaternion.Identity, new(10)) };

        private RenderInstance House(ulong id, Vector3 place)
        {
            const string asset = "mesh.world.settlement.house_village";
            AssetBounds box = _catalog.Get(AssetId.Parse(asset)).Bounds!.Value;
            return new(new((uint)id, 1), new(Center + place, Quaternion.CreateFromYawPitchRoll(id * .8f, 0, 0), new(box.MaxX - box.MinX, box.MaxY - box.MinY, box.MaxZ - box.MinZ)),
                new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World, WorldFeature: new(WorldVisualId.PropCrate, WorldPresentationKind.Prop, default, false))
            { Decoration = new(id, asset, 0, 1) { IsSettlement = true } };
        }

        private static RenderWorld World(RenderInstance[] items)
        {
            var snapshots = new PresentationSnapshotBuffer();
            snapshots.Publish(new(new SimulationTick(1), TimeSpan.FromMilliseconds(50), items.Length, items));
            var world = new RenderWorld();
            Assert.True(world.Update(snapshots));
            return world;
        }

        public void Dispose() { _objects.Dispose(); _terrain.Dispose(); _graphics.Dispose(); _window.Dispose(); _platform.Dispose(); }
    }
}
