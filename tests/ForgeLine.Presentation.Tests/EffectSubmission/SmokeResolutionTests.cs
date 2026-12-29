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
    [InlineData(45, ParticleQuality.Low)]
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
        private static readonly Vector3 Center = new(128, 0, 128);

        internal Stage(ParticleQuality quality, RenderInstance[]? smoke = null)
        {
            _quality = quality;
            _window = _platform.CreateWindow(new("FORGELINE Smoke Resolution", Width, Height));
            _graphics = GraphicsDeviceFactory.CreateForWindow(_window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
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
            for (int i = 0; i < 30; i++) particles.Prepare(_smoke, camera, Width, Height, .1);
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
            return picture;
        }

        internal static void Save(string name, params byte[][] pictures)
        {
            string output = Path.Combine(AppContext.BaseDirectory, "smoke-resolution");
            Directory.CreateDirectory(output);
            for (int i = 0; i < pictures.Length; i++) TerrainCaptureImage.WritePng(Path.Combine(output, $"{name}-{i}.png"), Width, Height, pictures[i]);
        }

        private static RenderInstance Wall(uint id, Vector3 place) =>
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
