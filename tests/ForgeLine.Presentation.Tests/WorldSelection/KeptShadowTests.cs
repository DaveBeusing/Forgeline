using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.WorldSelection;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests.WorldSelection;

/// <summary>A frame with kept shadows has to look like one that draws all of them.</summary>
[Collection("Native scene output")]
public sealed class KeptShadowTests
{
    private const int Width = 480, Height = 270;

    [Fact]
    public void NormalCapturesAndASingleViewDrawFreshShadows()
    {
        using Stage kept = new(true, false), fresh = new(true, false) { Keeps = { Enabled = false } };
        var battle = new SelectionBattle(1200, half: 170);
        var camera = new RtsCamera(new() { InitialDistance = 90 });
        for (int frame = 0; frame < 3; frame++) kept.Draw(camera, battle.World, 1);
        Assert.True(kept.Keeps.Reuses > 0);
        long reuses = kept.Keeps.Reuses;
        kept.KeepInCaptures = false;
        AssertSame(fresh.Draw(camera, battle.World, 1), kept.Draw(camera, battle.World, 1), 0, "Normal capture");
        Assert.Equal(default, kept.LastPlan);
        Assert.Equal(reuses, kept.Keeps.Reuses);
        kept.KeepInCaptures = true;
        kept.Draw(camera, battle.World, 1);
        Assert.Equal(6u, kept.LastPlan.Renewed);
        using var single = new Stage(true, false, quality: DirectionalShadowQuality.Low);
        for (int frame = 0; frame < 3; frame++) single.Draw(camera, battle.World, 1);
        Assert.Equal(default, single.LastPlan);
        Assert.Equal(0, single.Generation);
        Assert.Equal(0, single.Keeps.Reuses);
        Assert.True(single.ShadowCasters > 0);
    }

    [Fact]
    public void AResizeCanReuseTheSurvivingMapAndStillMatchesAFreshFrame()
    {
        using Stage kept = new(true, false), fresh = new(true, false) { Keeps = { Enabled = false } };
        var battle = new SelectionBattle(1200, half: 170);
        var camera = new RtsCamera(new() { InitialDistance = 90 });
        for (int frame = 0; frame < 3; frame++) kept.Draw(camera, battle.World, 1);
        int generation = kept.Generation;
        kept.Resize(Width * 2, Height * 2); fresh.Resize(Width * 2, Height * 2);
        AssertSame(fresh.Draw(camera, battle.World, 1), kept.Draw(camera, battle.World, 1), 0, "Resized frame");
        Assert.Equal(generation, kept.Generation);
        Assert.Equal(6u, kept.LastPlan.Kept);
        Assert.Equal(0u, kept.LastPlan.Renewed);
    }

    [Fact]
    public void LostSelectorCapacityRenewsBeforeUsingTheLargerWorld()
    {
        using Stage kept = new(true, false), fresh = new(true, false) { Keeps = { Enabled = false } };
        var battle = new SelectionBattle(1200, half: 170);
        var camera = new RtsCamera(new() { InitialDistance = 90 });
        for (int frame = 0; frame < 3; frame++) kept.Draw(camera, battle.World, 1);
        var added = new SelectionBattle(4000, half: 170, seed: 9);
        battle.Instances.AddRange(added.Instances.Select(item => item with { Entity = new(item.Entity.Index + 100_000, item.Entity.Generation) }));
        battle.Publish();
        AssertSame(fresh.Draw(camera, battle.World, 1), kept.Draw(camera, battle.World, 1), 0, "Expanded selector");
        Assert.True(kept.LastLostBeforePlan);
        Assert.Equal(6u, kept.LastPlan.Renewed);
        Assert.True(kept.ShadowCasters > 0);
    }

    [Fact]
    public void MissingRetainedTerrainCoverageIsRenewedBeforeReuse()
    {
        using Stage kept = new(false, false), fresh = new(false, false) { Keeps = { Enabled = false } };
        var battle = new SelectionBattle(500, half: 170);
        var camera = new RtsCamera(new() { InitialDistance = 90 });
        // A legal zero draw allowance deliberately leaves the retained map without ground coverage.
        kept.KeptTerrainBudget = 0;
        kept.Draw(camera, battle.World, 1);
        kept.KeptTerrainBudget = 128;
        AssertSame(fresh.Draw(camera, battle.World, 1), kept.Draw(camera, battle.World, 1), 0, "Restored terrain coverage");
        Assert.Equal(6u, kept.LastPlan.Renewed);
        kept.Draw(camera, battle.World, 1);
        Assert.Equal(0u, kept.LastPlan.Renewed);
        Assert.True(kept.Keeps.Reuses > 0);
    }

    [Fact]
    public void PlantsThatStopThrowingShadowsFarAwayRenewTheRetainedViews()
    {
        using Stage kept = new(true, true), fresh = new(true, true) { Keeps = { Enabled = false } };
        var world = ChunkDecorationFixture.World(new(ChunkDecorationFixture.Generate(100, 1)));
        var camera = ChunkDecorationFixture.Camera(new(128, 0, 128), 90);
        for (int frame = 0; frame < 3; frame++) kept.Draw(camera, world, 1);
        fresh.Draw(camera, world, 1);
        int all = fresh.DecorationShadowCasters;
        foreach (bool near in (bool[])[true, false])
        {
            kept.NearPlantShadows = fresh.NearPlantShadows = near;
            AssertSame(fresh.Draw(camera, world, 1), kept.Draw(camera, world, 1), 0, near ? "Only near" : "Everywhere again");
            if (near) Assert.InRange(fresh.DecorationShadowCasters, 1, all - 1); else Assert.Equal(all, fresh.DecorationShadowCasters);
        }
    }

    [Fact]
    public void AnotherDecorationSourceRenewsTheRetainedViews()
    {
        using Stage kept = new(true, true), fresh = new(true, true) { Keeps = { Enabled = false } };
        var first = ChunkDecorationFixture.World(new(ChunkDecorationFixture.Generate(100, 1)));
        var next = ChunkDecorationFixture.World(new(ChunkDecorationFixture.Generate(120, 1, heightMillimeters: 32000)));
        var camera = ChunkDecorationFixture.Camera(new(128, 0, 128), 90);
        for (int frame = 0; frame < 3; frame++) kept.Draw(camera, first, 1);
        Assert.True(kept.DecorationShadowCasters > 0);
        Assert.True(kept.Keeps.Reuses > 0);
        AssertSame(fresh.Draw(camera, next, 1), kept.Draw(camera, next, 1), 0, "Changed decoration source");
        Assert.Equal(6u, kept.LastPlan.Renewed);
        Assert.True(kept.DecorationShadowCasters > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANativeMapRecreatedForTheSameQualityRenewsEveryKeptView(bool card)
    {
        using Stage kept = new(card, false), fresh = new(card, false) { Keeps = { Enabled = false } };
        var battle = new SelectionBattle(1200, half: 170);
        var camera = new RtsCamera(new() { InitialDistance = 90 });
        for (int frame = 0; frame < 3; frame++) kept.Draw(camera, battle.World, 1);
        Assert.True(kept.Keeps.Reuses > 0);
        Assert.Equal(0u, kept.LastPlan.Renewed);
        long before = kept.Keeps.Renewals;
        kept.RecreateShadowMap();
        AssertSame(fresh.Draw(camera, battle.World, 1), kept.Draw(camera, battle.World, 1), 0, "Recreated map");
        Assert.Equal(6u, kept.LastPlan.Kept);
        Assert.Equal(6u, kept.LastPlan.Renewed);
        Assert.Equal(before + 2, kept.Keeps.Renewals);
        Assert.True(kept.ShadowCasters > 0);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void ABattleBeforeAStillCameraLooksExactlyTheSame(bool card, bool assets)
    {
        using Stage kept = new(card, assets), fresh = new(card, assets) { Keeps = { Enabled = false } };
        var battle = new SelectionBattle(card ? 1500 : 500, half: 170);
        var camera = new RtsCamera(new() { InitialDistance = 90 });
        for (int picture = 0; picture < 15; picture++)
        {
            if (picture % 3 == 0) battle.Tick();
            AssertSame(fresh.Draw(camera, battle.World, picture % 3 / 3f), kept.Draw(camera, battle.World, picture % 3 / 3f), 0, $"Picture {picture}");
        }
        Assert.Equal(0, fresh.Keeps.Reuses);
        Assert.True(kept.Keeps.Reuses > 0, $"{kept.Keeps.Renewals} renewals.");
        if (!card) return;
        // The last picture has renewed nothing, so its moving casters are all that it has drawn.
        int still = 0, moving = 0;
        for (int cascade = 1; cascade < 3; cascade++) { still += kept.Casters(CardView.Still + cascade); moving += kept.Casters(CardView.FirstShadow + cascade); }
        Assert.Equal(0, still);
        Assert.InRange(moving, 1, (fresh.Casters(CardView.FirstShadow + 1) + fresh.Casters(CardView.FirstShadow + 2)) * 3 / 4);
    }

    [Fact]
    public void AFlightOverTheLandShowsNoVisibleDifference()
    {
        TerrainWorld land = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        VisualReferenceScene scene = VisualReferenceScene.Create(VisualReferenceSceneKind.BattleVillage, land, runtimeAssets: CardSelectionTests.Assets.Value);
        using Stage kept = new(true, true, land), fresh = new(true, true, land) { Keeps = { Enabled = false } };
        var snapshots = new PresentationSnapshotBuffer();
        snapshots.Publish(scene.Snapshot);
        var world = new RenderWorld();
        Assert.True(world.Update(snapshots));
        var camera = new RtsCamera(RtsVisualReference.CreatePictureCameraSettings(scene.Target, RtsReferenceZoom.NormalGameplay, 110));
        RtsCameraState start = camera.CaptureState();
        for (int picture = 0; picture < 14; picture++)
        {
            camera.ApplyState(start with
            {
                Target = start.Target + new Vector3(picture * 2f, 0, picture * 1.2f), YawRadians = start.YawRadians + picture * .01f, Distance = start.Distance * (1 + picture * .015f)
            });
            byte[] expected = fresh.Draw(camera, world, 1), actual = kept.Draw(camera, world, 1);
            AssertSame(expected, actual, Width * Height / 500, $"Picture {picture}");
        }
        Assert.True(kept.Keeps.Reuses > kept.Keeps.Renewals, $"{kept.Keeps.Reuses} reuses, {kept.Keeps.Renewals} renewals.");
    }

    [Fact]
    public void TheShadowOfADestroyedBuildingGoesWithIt()
    {
        using Stage kept = new(true, false), fresh = new(true, false) { Keeps = { Enabled = false } };
        var battle = new SelectionBattle(1200, half: 400);
        battle.Instances.RemoveAll(static item => Vector3.Distance(item.Transform.Position, default) < 80);
        var tower = new RenderInstance(new(900_000, 1), new(new(0, 10, 0), Quaternion.Identity, new(12, 20, 12)), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World, 900_000);
        battle.Instances.Add(tower);
        battle.Publish(); battle.Publish();
        var camera = new RtsCamera(new() { InitialDistance = 90 });
        byte[] standing = [];
        for (int i = 0; i < 4; i++) standing = kept.Draw(camera, battle.World, 1);
        long before = kept.Keeps.Renewals;
        kept.Draw(camera, battle.World, 1);
        Assert.Equal(before, kept.Keeps.Renewals);
        // Damaged, so that it looks different, then moved, then gone.
        foreach (int step in new[] { 0, 1, 2 })
        {
            battle.Instances.RemoveAt(battle.Instances.Count - 1);
            if (step == 0) battle.Instances.Add(tower with { Transform = tower.Transform with { Position = new(20, 10, 9) } });
            if (step == 1) battle.Instances.Add(tower with { Transform = tower.Transform with { Position = new(20, 10, 9), Scale = new(8, 5, 30) } });
            battle.Publish();
            foreach (float alpha in new[] { .3f, .9f })
            {
                byte[] actual = kept.Draw(camera, battle.World, alpha);
                AssertSame(fresh.Draw(camera, battle.World, alpha), actual, 0, $"Step {step}");
                Assert.False(standing.AsSpan().SequenceEqual(actual));
            }
        }
        Assert.True(kept.Keeps.Renewals > before);
    }

    [Fact]
    public void AnotherMatchKeepsNothingOfTheLast()
    {
        using Stage kept = new(true, false), fresh = new(true, false) { Keeps = { Enabled = false } };
        SelectionBattle first = new(1500, half: 150), second = new(1500, half: 150, seed: 9, session: 2);
        var camera = new RtsCamera(new() { InitialDistance = 90 });
        for (int i = 0; i < 3; i++) { kept.Draw(camera, first.World, 1); fresh.Draw(camera, first.World, 1); }
        first.Continue(second);
        for (int i = 0; i < 3; i++) AssertSame(fresh.Draw(camera, second.World, 1), kept.Draw(camera, second.World, 1), 0, $"Picture {i}");
    }

    private static void AssertSame(byte[] expected, byte[] actual, int allowed, string name)
    {
        Assert.Equal(expected.Length, actual.Length);
        int differing = 0;
        for (int i = 0; i + 3 < expected.Length; i += 4)
            if (allowed == 0 ? !expected.AsSpan(i, 3).SequenceEqual(actual.AsSpan(i, 3)) :
                Enumerable.Range(i, 3).Any(at => Math.Abs(expected[at] - actual[at]) > 24)) differing++;
        Assert.True(differing <= allowed, $"{name}: {differing} pixels differ.");
    }

    private sealed class Stage : IDisposable
    {
        private readonly WindowsPlatform _platform = new();
        private readonly ForgeLine.Platform.IWindow _window;
        private readonly IGraphicsDevice _graphics;
        private readonly SimpleInstanceRenderer _objects;
        private readonly TerrainRenderer _terrain;
        internal KeptShadows Keeps { get; } = new();
        internal KeptShadowPlan LastPlan { get; private set; }
        internal int ShadowCasters => _graphics.Diagnostics.DirectionalShadows!.Value.SubmittedCasters;
        internal bool NearPlantShadows { get => _objects.NearPlantShadows; set => _objects.NearPlantShadows = value; }
        internal int DecorationShadowCasters => _objects.DecorationDiagnostics.Shadow.RuntimeMeshInstances;
        internal int Generation => ((D3D12GraphicsDevice)_graphics).KeptShadowGeneration;
        internal bool LastLostBeforePlan { get; private set; }
        internal int KeptTerrainBudget { get; set; } = 128;
        internal bool KeepInCaptures { set => ((D3D12GraphicsDevice)_graphics).KeepsShadowsInCaptures = value; }

        internal void Resize(int width, int height)
        {
            _graphics.Resize(width, height);
            bool recorded = false;
            var view = new GraphicsDirectionalShadowFrame(Matrix4x4.Identity, Vector3.Zero, 1, 1);
            var views = new GraphicsShadowCascades(Enumerable.Repeat(view, _graphics.DirectionalShadows.CascadeCount).ToArray());
            _graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
            {
                recorded = true;
                context.BeginDirectionalShadowPass(views);
                context.EndDirectionalShadowPass();
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            Assert.True(recorded);
            _graphics.WaitForIdle();
        }

        internal void RecreateShadowMap()
        {
            _graphics.ConfigureDirectionalShadows(default);
            _graphics.ConfigureDirectionalShadows(new(DirectionalShadowQuality.Medium));
        }

        internal Stage(bool card, bool assets, TerrainWorld? land = null, DirectionalShadowQuality quality = DirectionalShadowQuality.Medium)
        {
            _window = _platform.CreateWindow(new("FORGELINE Kept Shadow Test", Width, Height));
            _graphics = GraphicsDeviceFactory.CreateForWindow(_window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
            _graphics.ConfigureDirectionalShadows(new(quality));
            _graphics.ConfigureSceneOutput(new(true, 1, false));
            _graphics.ConfigureParticleDepth(true);
            ((D3D12GraphicsDevice)_graphics).KeepsShadowsInCaptures = true;
            _objects = new(_graphics, assets ? CardSelectionTests.Assets.Value : null) { SelectsOnCard = card, WritesFromTables = card, LeavesOutHidden = card && !assets };
            _terrain = land is null ? new(_graphics, CreateGround()) :
                new(_graphics, land, runtimeAssets: CardSelectionTests.Assets.Value, presentationProfile: TerrainPresentationProfile.CreateCentralDivide(CardSelectionTests.Assets.Value));
        }

        internal byte[] Draw(RtsCamera camera, RenderWorld world, float alpha)
        {
            ulong submitted = _graphics.Diagnostics.Surface.SubmittedFrameCount;
            bool recorded = false;
            int width = _graphics.Diagnostics.Surface.Width, height = _graphics.Diagnostics.Surface.Height;
            GraphicsShadowCascades shadows = DirectionalShadowProjection.Create(camera, width, height, SceneLightingSettings.Default, _graphics.DirectionalShadows, steady: true);
            _terrain.Prepare(camera, width, height);
            _objects.Prepare(camera, world, new(width, height, alpha, shadows, 100_000, 1) { KeepsShadows = Keeps.Enabled });
            byte[] result = _graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                recorded = true;
                context.BeginDirectionalShadowPass(shadows);
                LastLostBeforePlan = _objects.KeptShadowsLost;
                KeptShadowPlan plan = Keeps.Plan(context, shadows, camera, _terrain, _objects);
                LastPlan = plan;
                Assert.Equal(0u, (plan.Kept | plan.Renewed) & 1u);
                int limit = _graphics.DirectionalShadows.MaximumCasters * GraphicsDirectionalShadowSettings.KeptShare, draws = _graphics.DirectionalShadows.MaximumDraws;
                for (int i = 0; i < shadows.Count; i++)
                    if (plan.Renews(i)) { context.RenewKeptShadow(i); Record(i, ShadowPart.Still); }
                if (plan.Kept != 0) context.UseKeptShadows(plan.Kept);
                for (int i = 0; i < shadows.Count; i++)
                {
                    if (i > 0) context.SelectShadowCascade(i);
                    Record(i, plan.Keeps(i) ? ShadowPart.Moving : ShadowPart.All);
                }
                context.EndDirectionalShadowPass();
                _terrain.Render(context, camera);
                _objects.Render(context, camera, world, alpha, 1);
                context.BeginPass(GraphicsFramePass.Overlay);

                void Record(int cascade, ShadowPart part)
                {
                    if (part != ShadowPart.Moving) _terrain.RenderShadow(context, shadows[cascade], part == ShadowPart.Still ? KeptTerrainBudget : 128, part == ShadowPart.Still);
                    _objects.RenderShadow(context, camera, world, alpha, shadows[cascade], limit, draws, 1, part);
                }
            });
            _objects.Submit(); _objects.Retire();
            _graphics.WaitForIdle();
            Assert.True(recorded, "The native shadow recording callback must execute.");
            Assert.Equal(submitted + 1, _graphics.Diagnostics.Surface.SubmittedFrameCount);
            Assert.False(_graphics.Diagnostics.Surface.IsOccluded);
            Assert.Equal(width * height * 4, result.Length);
            return result;
        }

        /// <summary>What the last picture has drawn from one of the lists.</summary>
        internal int Casters(int list)
        {
            CardSelector selector = _objects.Selector!;
            int bytes = (int)selector.Arguments.Description.SizeInBytes, casters = 0;
            using IGraphicsBuffer copy = _graphics.CreateBuffer(new((ulong)bytes, GraphicsBufferMemory.Readback));
            bool copied = false;
            ulong submitted = _graphics.Diagnostics.Surface.SubmittedFrameCount;
            _graphics.RenderFrame(GraphicsColor.ForgeLineClear, context => { context.CopyBuffer(selector.Arguments, copy, bytes); copied = true; });
            _graphics.WaitForIdle();
            Assert.True(copied, "Actual GPU caster arguments must be copied.");
            Assert.Equal(submitted + 1, _graphics.Diagnostics.Surface.SubmittedFrameCount);
            var arguments = new GraphicsDrawIndexedArguments[bytes / GraphicsDrawIndexedArguments.SizeInBytes];
            copy.GetData<GraphicsDrawIndexedArguments>(arguments);
            for (int group = 0; group < _objects.CardGroupCount; group++) casters += (int)arguments[selector.ArgumentOffset(list, group) / GraphicsDrawIndexedArguments.SizeInBytes].InstanceCount;
            return casters;
        }

        private static TerrainWorld CreateGround()
        {
            var settings = new WorldGridSettings { ChunkSizeMeters = 128, HeightSamplesPerSide = 9 };
            var chunks = new List<TerrainChunk>();
            for (int z = -4; z < 4; z++)
                for (int x = -4; x < 4; x++) chunks.Add(new(new(x, z), new(settings.HeightSamplesPerSide, settings.ChunkSizeMeters, new float[settings.HeightSamplesPerSide * settings.HeightSamplesPerSide])));
            return new(settings, chunks);
        }

        public void Dispose() { _objects.Dispose(); _terrain.Dispose(); _graphics.Dispose(); _window.Dispose(); _platform.Dispose(); }
    }
}
