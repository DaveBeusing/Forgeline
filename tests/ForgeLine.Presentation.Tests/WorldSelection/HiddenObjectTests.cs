using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.WorldSelection;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests.WorldSelection;

[Collection("Native scene output")]
public sealed class HiddenObjectTests
{
    private const int Width = 480, Height = 270;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void LeavingOutHiddenObjectsNeverChangesThePicture(bool assets, bool highlights)
    {
        using var stage = new Stage();
        using SimpleInstanceRenderer less = stage.CreateRenderer(assets, highlights), all = stage.CreateRenderer(assets, highlights);
        all.LeavesOutHidden = false;
        var battle = new SelectionBattle(3000, half: 170);
        // Walls that hide a part of the battle.
        AddWalls(battle, 60);
        var random = new Random(603);
        var camera = new RtsCamera(new() { InitialDistance = 40 });
        long shown = 0, hidden = 0, late = 0;
        for (int picture = 0; picture < 36; picture++)
        {
            if (picture % 3 == 0) battle.Tick();
            RtsCameraState state = camera.CaptureState();
            // Small steps, then a jump to another place and direction.
            camera.ApplyState(picture % 6 != 5 ? state with { YawRadians = state.YawRadians + .1f, Target = state.Target + new Vector3(1, 0, 1) } : state with
            {
                Target = new(random.NextSingle() * 240 - 120, 0, random.NextSingle() * 240 - 120), YawRadians = random.NextSingle() * 6,
                PitchRadians = -.3f - random.NextSingle() * .9f, Distance = 25 + random.NextSingle() * 120
            });
            // Now and then a picture shows everything, as when it stops to be worth the time.
            less.LeavesOutHidden = picture % 8 != 7;
            byte[] expected = stage.Draw(all, camera, battle, picture, highlights), actual = stage.Draw(less, camera, battle, picture, highlights);
            Assert.True(expected.AsSpan().SequenceEqual(actual), $"Picture {picture} differs, {less.LastDiagnostics.HiddenInstances} objects were hidden.");
            shown += less.LastDiagnostics.ChosenByGraphicsCard; hidden += less.LastDiagnostics.HiddenInstances;
            Assert.Equal(0, all.LastDiagnostics.HiddenInstances);
            // What comes into view after a jump has draw calls of its own.
            late += less.LastDiagnostics.LateDrawCalls;
            Assert.Equal(0, all.LastDiagnostics.LateDrawCalls);
        }
        Assert.True(hidden > shown / 40, $"{hidden} of {shown} objects were hidden.");
        Assert.True(late > 0);
    }

    [Theory]
    [InlineData(VisualReferenceSceneKind.BattleVillage)]
    [InlineData(VisualReferenceSceneKind.BattleOpenField)]
    [InlineData(VisualReferenceSceneKind.BattleStress)]
    public void AFlightThroughTheReferenceBattlesLooksTheSame(VisualReferenceSceneKind kind)
    {
        RuntimeAssetCatalog assets = CardSelectionTests.Assets.Value;
        TerrainWorld land = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        VisualReferenceScene scene = VisualReferenceScene.Create(kind, land, runtimeAssets: assets);
        using var stage = new Stage();
        using SimpleInstanceRenderer less = stage.CreateRenderer(true, false), all = stage.CreateRenderer(true, false);
        using TerrainRenderer terrain = stage.CreateTerrain(land, assets);
        (less.LeavesOutHidden, all.LeavesOutHidden) = (true, false);
        var snapshots = new PresentationSnapshotBuffer();
        snapshots.Publish(scene.Snapshot);
        var world = new RenderWorld();
        Assert.True(world.Update(snapshots));
        long drawn = 0, whole = 0;
        foreach (float distance in new[] { 40f, 120f })
            for (int step = 0; step < 2; step++)
            {
                // Two pictures from every place: the first after a jump, the second after a small turn.
                RtsCameraSettings settings = RtsVisualReference.CreatePictureCameraSettings(scene.Target, RtsReferenceZoom.NormalGameplay, distance);
                var camera = new RtsCamera(settings);
                RtsCameraState state = camera.CaptureState();
                camera.ApplyState(state with { YawRadians = state.YawRadians + step * .03f, Target = state.Target + new Vector3(-10, 0, -6) });
                byte[] expected = stage.Draw(all, camera, world, 1, 1, terrain), actual = stage.Draw(less, camera, world, 1, 1, terrain);
                Assert.True(expected.AsSpan().SequenceEqual(actual), $"Picture {step} from {distance} m differs.");
                whole += stage.Triangles(all, CardView.Main); drawn += stage.Triangles(less, CardView.Main) + stage.Triangles(less, CardView.Late);
            }
        Assert.InRange(drawn, 1, whole);
    }

    [Fact]
    public void FromFarAwayNothingIsCompared()
    {
        using var stage = new Stage();
        using SimpleInstanceRenderer renderer = stage.CreateRenderer(false, false);
        var battle = new SelectionBattle(2000, half: 100);
        var camera = new RtsCamera(new() { InitialDistance = SimpleInstanceRenderer.FarthestHiding + 1, MaximumDistance = 4000 });
        renderer.LeavesOutHidden = true;
        for (int picture = 0; picture < 5; picture++) stage.Draw(renderer, camera, battle, picture, false);
        Assert.True(renderer.LastDiagnostics.ChosenByGraphicsCard > 0);
        Assert.Equal(0, renderer.LastDiagnostics.HiddenInstances);
    }

    [Fact]
    public void TheComparisonStopsWhereNothingIsCovered()
    {
        var benefit = new HidingBenefit();
        CardCounts few = Counts(HidingBenefit.FewestParts - 1, 0, false), open = Counts(5000, 20, true), town = Counts(5000, 2000, true);
        Assert.False(benefit.Next(few));
        Assert.True(benefit.Next(Counts(5000, 0, false)));
        // The first results are not there yet.
        for (int i = 0; i < 20; i++) Assert.True(benefit.Next(Counts(5000, 0, false)));
        for (int i = 0; i < 100; i++) Assert.True(benefit.Next(town));
        // A few open pictures change nothing.
        for (int i = 0; i < HidingBenefit.Patience - 1; i++) Assert.True(benefit.Next(open));
        Assert.True(benefit.Next(town));
        for (int i = 0; i < HidingBenefit.Patience - 1; i++) Assert.True(benefit.Next(open));
        Assert.False(benefit.Next(open));
        for (int i = 0; i < HidingBenefit.Pause - 1; i++) Assert.False(benefit.Next(open));
        Assert.True(benefit.Next(open));
        Assert.False(benefit.Next(few));

        static CardCounts Counts(int parts, int covered, bool compared) => new(parts, parts, 0, 0, parts, parts, parts, 0, 0, false) { CoveredParts = covered, Compared = compared };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheRendererComparesOnlyBehindWalls(bool walls)
    {
        using var stage = new Stage();
        using SimpleInstanceRenderer renderer = stage.CreateRenderer(false, false);
        var battle = new SelectionBattle(6000, half: 200);
        if (walls) AddWalls(battle, 60);
        battle.Tick();
        var camera = new RtsCamera(new() { InitialDistance = 60 });
        camera.ApplyState(camera.CaptureState() with { PitchRadians = walls ? -.3f : -1.4f, Distance = walls ? 60 : 160 });
        int hidden = 0;
        for (int picture = 0; picture < 30; picture++)
        {
            stage.Draw(renderer, camera, battle, 1, false);
            if (picture >= 25) hidden += renderer.LastDiagnostics.HiddenInstances;
        }
        Assert.True(renderer.Selector!.Counts.Parts > HidingBenefit.FewestParts);
        Assert.True(walls == renderer.Selector.Counts.Compared && walls == hidden > 0, $"{hidden} hidden, {renderer.Selector.Counts}");
    }

    private static void AddWalls(SelectionBattle battle, uint count)
    {
        for (uint i = 0; i < count; i++)
            battle.Instances.Add(new(new(100_000 + i, 1), new(new(i % 10 * 36 - 162, 8, i / 10 * 60 - 150), Quaternion.CreateFromAxisAngle(Vector3.UnitY, i * .7f), new(34, 22, 3)),
                new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World, 100_000 + i));
    }

    private sealed class Stage : IDisposable
    {
        private readonly WindowsPlatform _platform = new();
        private readonly ForgeLine.Platform.IWindow _window;
        private readonly IGraphicsDevice _graphics;

        internal Stage()
        {
            _window = _platform.CreateWindow(new("FORGELINE Hidden Object Test", Width, Height));
            _graphics = GraphicsDeviceFactory.CreateForWindow(_window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
            _graphics.ConfigureSceneOutput(new(true, 1, false));
            _graphics.ConfigureParticleDepth(true);
        }

        internal SimpleInstanceRenderer CreateRenderer(bool assets, bool highlights) =>
            new(_graphics, assets ? CardSelectionTests.Assets.Value : null, unitHighlights: highlights) { SelectsOnCard = true, WritesFromTables = true };

        internal byte[] Draw(SimpleInstanceRenderer renderer, RtsCamera camera, SelectionBattle battle, int picture, bool highlights)
        {
            if (highlights) renderer.ConfigureHighlights(new(SelectionBattle.Player, Selected: [.. battle.Instances.Take(20).Select(static item => item.Entity)]), new TacticalDisplaySettings(), 1);
            return Draw(renderer, camera, battle.World, picture % 3 / 3f, picture * .02);
        }

        internal TerrainRenderer CreateTerrain(TerrainWorld land, RuntimeAssetCatalog assets) =>
            new(_graphics, land, runtimeAssets: assets, presentationProfile: TerrainPresentationProfile.CreateCentralDivide(assets));

        internal byte[] Draw(SimpleInstanceRenderer renderer, RtsCamera camera, RenderWorld world, float alpha, double seconds, TerrainRenderer? terrain = null)
        {
            terrain?.Prepare(camera, Width, Height);
            renderer.Prepare(camera, world, new(Width, Height, alpha, null, 0, seconds));
            byte[] result = _graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context =>
            {
                terrain?.Render(context, camera);
                renderer.Render(context, camera, world, alpha, seconds);
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            renderer.Submit(); renderer.Retire();
            _graphics.WaitForIdle();
            return result;
        }

        /// <summary>What the last picture has drawn from one of the lists.</summary>
        internal long Triangles(SimpleInstanceRenderer renderer, int list)
        {
            CardSelector selector = renderer.Selector!;
            int bytes = (int)selector.Arguments.Description.SizeInBytes;
            using IGraphicsBuffer copy = _graphics.CreateBuffer(new((ulong)bytes, GraphicsBufferMemory.Readback));
            _graphics.RenderFrame(GraphicsColor.ForgeLineClear, context => context.CopyBuffer(selector.Arguments, copy, bytes));
            _graphics.WaitForIdle();
            var arguments = new GraphicsDrawIndexedArguments[bytes / GraphicsDrawIndexedArguments.SizeInBytes];
            copy.GetData<GraphicsDrawIndexedArguments>(arguments);
            long triangles = 0;
            for (int group = 0; group < renderer.CardGroupCount; group++)
            {
                GraphicsDrawIndexedArguments call = arguments[selector.ArgumentOffset(list, group) / GraphicsDrawIndexedArguments.SizeInBytes];
                triangles += (long)call.IndexCount * call.InstanceCount / 3;
            }
            return triangles;
        }

        public void Dispose() { _graphics.Dispose(); _window.Dispose(); _platform.Dispose(); }
    }
}
