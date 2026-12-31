using System.Diagnostics;
using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Simulation;
using ForgeLine.World;
using ForgeLine.Intelligence;
using Xunit;

namespace ForgeLine.Presentation.Tests.WorldSelection;

/// <summary>The graphics card has to place the same plants as the processor and to thin them out evenly.</summary>
[Collection("Native scene output")]
public sealed partial class SceneryOnCardTests
{
    private const int MaterialWord = 20;
    private const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
    private static RuntimeAssetCatalog Assets => CardSelectionTests.Assets.Value;

    [Fact]
    public void CopiedSettlementStagesAndFactionSwitchUseTheSameCpuAndCardMeshes()
    {
        string[] names = ["house_cottage", "apartment_hit", "office", "water_tower"];
        var objects = names.SelectMany((name, family) => Enumerable.Range(0, 4).Select(stageIndex =>
            new SettlementObject(SettlementCatalog.IndexOf(name), 32000 + stageIndex * 60000, 0, 32000 + family * 60000,
                0, 1000, 255))).ToArray();
        var plan = new SettlementPlan(objects, [], [], [], [], null);
        var scenery = ChunkDecorationFixture.Settlement(plan);
        var known = objects.Select((_, index) => new KnownSettlementBuilding(index, (SettlementBuildingStage)(index % 4), 1, null))
            .Where(item => item.Stage != SettlementBuildingStage.Intact).ToArray();
        var chunks = scenery.Chunks.Select(chunk => new SettlementBuildingChunkRevision(chunk.Coordinate, 1)).ToArray();
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = Card(stage), reference = stage.CreateReference(Assets);
        card.AnimateCollapses = reference.AnimateCollapses = false;
        var camera = ChunkDecorationFixture.Camera(new(122, 0, 122), 420);
        var world = new RenderWorld();
        world.Replace(new(new(1), TimeSpan.FromMilliseconds(50), 0, [], sessionId: new(1)) { ChunkDecorations = scenery,
            SettlementDamage = new(new(1), Array.AsReadOnly(known), Array.AsReadOnly(chunks), 1) });
        CompareCurrent(0);
        world.Replace(new(new(2), TimeSpan.FromMilliseconds(50), 0, [], sessionId: new(1)) { ChunkDecorations = scenery,
            SettlementDamage = new(new(1), Array.AsReadOnly(known), Array.AsReadOnly(chunks), 1) });
        CompareCurrent(.1);
        // A replay rewind keeps the same scene/session/faction, but its earlier history must clear old stage bits.
        world.Replace(new(new(0), TimeSpan.FromMilliseconds(50), 0, [], sessionId: new(1)) { ChunkDecorations = scenery,
            SettlementDamage = new(new(1), [], [], 0) });
        CompareCurrent(.2);
        // Same immutable item field, another faction with no observations: all stage bits must clear.
        world.Replace(new(new(2), TimeSpan.FromMilliseconds(50), 0, [], sessionId: new(1)) { ChunkDecorations = scenery,
            SettlementDamage = new(new(2), [], [], 1) });
        CompareCurrent(.3);
        world.Replace(new(new(3), TimeSpan.FromMilliseconds(50), 0, [], sessionId: new(1)) { ChunkDecorations = scenery,
            SettlementDamage = new(new(1), Array.AsReadOnly(known), Array.AsReadOnly(chunks), 1) });
        CompareCurrent(.4);
        world.Replace(new(new(1), TimeSpan.FromMilliseconds(50), 0, [], sessionId: new(2)) { ChunkDecorations = scenery,
            SettlementDamage = new(new(1), [], [], 0) });
        CompareCurrent(.5);
        world.Replace(new(new(3), TimeSpan.FromMilliseconds(50), 0, [], sessionId: new(1)) { ChunkDecorations = scenery,
            SettlementDamage = new(new(1), Array.AsReadOnly(known), Array.AsReadOnly(chunks), 1) });
        CompareCurrent(.6);

        void CompareCurrent(double seconds)
        {
            var request = new ViewRequest(camera, world, 1, seconds);
            List<DrawnRow>[] expected = stage.DrawReference(reference, request), actual = stage.Draw(card, request);
            Assert.True(card.Decorations!.OnCard);
            Assert.False(reference.Decorations!.OnCard);
            Assert.Equal(16, expected[^2].Count);
            AssertSettlementViews(expected, actual, expectMotion: false);
            Assert.Equal(0, card.DecorationDiagnostics.Render.FallbackMeshInstances);
        }
    }

    [Fact]
    public void WitnessedCollapseSectionsKeepMainShadowAndMovingRowsOnCpuAndCardPaths()
    {
        var plan = new SettlementPlan([new(SettlementCatalog.IndexOf("office"), 128000, 0, 128000, 0, 1000, 255),
            new(SettlementCatalog.IndexOf("house_cottage"), 176000, 0, 128000, 0, 1000, 255)], [], [], [], [], null);
        var scenery = ChunkDecorationFixture.Settlement(plan);
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = Card(stage), reference = stage.CreateReference(Assets);
        var world = new RenderWorld();
        var camera = ChunkDecorationFixture.Camera(new(152, 0, 128), 180);
        var changedChunks = scenery.Chunks.Select(chunk => new SettlementBuildingChunkRevision(chunk.Coordinate, 1)).ToArray();
        var known = new[] { new KnownSettlementBuilding(0, SettlementBuildingStage.Rubble, 2, 2), new KnownSettlementBuilding(1, SettlementBuildingStage.Rubble, 2, 2) };
        Draw(1, [], false);
        Draw(2, known, false);
        Draw(26, known, true);

        void Draw(ulong tick, KnownSettlementBuilding[] buildings, bool moving)
        {
            var sight = new FactionIntelligenceStore(); sight.BeginTick(new(tick)); sight.MarkVisibleCircle(new(1), new(152, 0, 128), 300);
            world.Replace(new(new(tick), TimeSpan.FromMilliseconds(50), 0, [], sight.Capture(new(1)), sessionId: new(1))
                { ChunkDecorations = scenery, SettlementDamage = new(new(1), Array.AsReadOnly(buildings),
                    buildings.Length == 0 ? [] : Array.AsReadOnly(changedChunks), tick == 1 ? 0UL : 1UL) });
            var request = new ViewRequest(camera, world, 1, tick * .05);
            List<DrawnRow>[] expected = stage.DrawReference(reference, request), actual = stage.Draw(card, request);
            AssertSettlementViews(expected, actual, moving);
            if (tick >= 2)
            {
                Assert.Equal(7, card.DecorationDiagnostics.SettlementInstances);
                Assert.True(card.DecorationDiagnostics.SettlementRender.RuntimeMeshInstances > 0);
                Assert.Equal(0, card.DecorationDiagnostics.SettlementRender.FallbackMeshInstances);
            }
        }
    }

    private static void AssertSettlementViews(List<DrawnRow>[] expected, List<DrawnRow>[] actual, bool expectMotion)
    {
        Assert.Equal(expected.Length, actual.Length);
        var main = Compare(expected[^2], actual[^2]);
        Assert.True(main.Missing.Count == 0 && main.Extra.Count == 0,
            $"Main rows differ; missing {main.Missing.Count}: {Describe(main.Missing)}; extra {main.Extra.Count}: {Describe(main.Extra)}");
        for (int view = 0; view < expected.Length - 2; view++) Assert.Empty(Compare(expected[view], actual[view]).Extra);
        var shadows = Compare(ShadowUnion(expected), ShadowUnion(actual));
        Assert.Empty(shadows.Missing); Assert.Empty(shadows.Extra);
        var motion = Compare(expected[^1], actual[^1]); Assert.Empty(motion.Missing); Assert.Empty(motion.Extra);
        if (expectMotion)
        {
            Assert.NotEmpty(expected[^1]); Assert.NotEmpty(actual[^1]);
            Assert.Contains(expected[^1], Moves);
            Assert.Contains(actual[^1], Moves);
        }

        static bool Moves(DrawnRow row) => Enumerable.Range(0, 16).Any(word => MathF.Abs(row.Words[word] - row.Words[word + 16]) > 2e-3f);

        static List<DrawnRow> ShadowUnion(List<DrawnRow>[] views) => views[..^2].SelectMany(view => view)
            .DistinctBy(row => (row.IndexCount, MathF.Round(row.Words[12], 2), MathF.Round(row.Words[13], 2), MathF.Round(row.Words[14], 2))).ToList();
    }

    [Theory]
    [InlineData(150, 0)]
    [InlineData(420, 3.2)]
    [InlineData(900, 2)]
    public void TheGraphicsCardPlacesTheSamePlantsAsTheProcessor(float distance, double seconds)
    {
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = Card(stage), reference = stage.CreateReference(Assets);
        RenderWorld world = World(new(ChunkDecorationFixture.Mixed()));
        RtsCamera camera = ChunkDecorationFixture.Camera(new(256, 0, 256), distance);
        var request = new ViewRequest(camera, world, 1, seconds);
        List<DrawnRow>[] expected = stage.DrawReference(reference, request), actual = stage.Draw(card, request);
        Assert.True(card.Decorations!.OnCard);
        Assert.False(reference.Decorations!.OnCard);
        Assert.True(expected[^2].Count > 300);
        for (int view = 0; view < expected.Length - 1; view++)
        {
            (List<DrawnRow> missing, List<DrawnRow> extra) = Compare(expected[view], actual[view]);
            Assert.True(extra.Count == 0, $"view {view}: {extra.Count} of {actual[view].Count} parts stand nowhere: {Describe(extra)}");
            // The box of the graphics card is tighter, so that plants beside the picture are missing.
            ViewFrustum frustum = ViewFrustum.FromViewProjection(view == expected.Length - 2 ? camera.GetMatrices(SelectionStage.Width, SelectionStage.Height).ViewProjection
                : SelectionStage.Shadows(request, stage.Graphics)[view].ViewProjection);
            // Shadows of the first cascades end within their view, so more of them are left to the first one alone.
            if (view < expected.Length - 2) continue;
            foreach (DrawnRow row in missing)
            {
                Vector3 place = new(row.Words[12], row.Words[13], row.Words[14]);
                Assert.False(frustum.Intersects(new AxisAlignedBounds(place, place)), $"view {view}: a plant at {place} is missing.");
            }
        }
        Assert.True(actual[..^2].Sum(static view => view.Count) > 0);

        // The next picture moves with the wind.
        request = request with { Seconds = seconds + .1 };
        List<DrawnRow> moves = stage.DrawReference(reference, request)[^1], moved = stage.Draw(card, request)[^1];
        (List<DrawnRow> still, List<DrawnRow> strange) = Compare(moves.FindAll(Moves), moved);
        Assert.Empty(strange.FindAll(Moves));
        Assert.True(still.Count * 20 <= moves.Count, $"{still.Count} of {moves.Count} moving plants are missing.");
        Assert.True(distance > 200 || moved.Count > 50);

        static bool Moves(DrawnRow row) => Enumerable.Range(0, 16).Any(word => MathF.Abs(row.Words[word] - row.Words[word + 16]) > 2e-3f);
    }

    [Fact]
    public void ShadowsOfLeavesFollowAPictureThatIsExchangedLater()
    {
        using var stage = new SelectionStage();
        AssetStreamingSettings.Configure(stage.Graphics, new(1024L * 1024 * 1024));
        using SimpleInstanceRenderer card = Card(stage);
        var request = new ViewRequest(ChunkDecorationFixture.Camera(new(256, 0, 256), 150), World(new(ChunkDecorationFixture.Mixed())), 1, 0);
        stage.Draw(card, request);
        card.SettleDetail(TimeSpan.FromSeconds(60));
        stage.Draw(card, request);

        // Only pictures change now, no meshes.
        var session = (RenderAssetSession)Private(card, "_runtimeAssets");
        var store = (ResidentAssetStore)typeof(RuntimeWorldAssetResources).GetProperty("Store", Hidden)!.GetValue(Private(session, "_resources"))!;
        var leaves = ((Dictionary<AssetId, RuntimeMaterialResources>)Private(store, "_materials")).Values.Where(static material => material.CutsShadows).Select(static material => material.BaseColorTexture).ToHashSet();
        AssetId[] pictures = [.. ((Dictionary<AssetId, RuntimeTextureResource>)Private(store, "_textures")).Where(pair => leaves.Contains(pair.Value.Texture)).Select(static pair => pair.Key)];
        Assert.NotEmpty(pictures);
        long meshes = store.MeshGeneration;
        foreach (AssetId id in pictures)
        {
            RuntimeTextureData data = RuntimeTextureData.FromPayload(Assets.Read(id).Payload);
            typeof(ResidentAssetStore).GetMethod("ShowTexture", Hidden)!.Invoke(store, [new StreamedTexture(id, data, 0), data, Math.Min(1, data.Mips.Count - 1)]);
        }
        Assert.Equal(meshes, store.MeshGeneration);
        Assert.True(stage.Draw(card, request)[..^2].Sum(static view => view.Count) > 0);

        static object Private(object owner, string field) => owner.GetType().GetField(field, Hidden)!.GetValue(owner)!;
    }

    [Fact]
    public void FewItemsAreDrawnTwiceWhileTheCameraZooms()
    {
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = Card(stage);
        card.ThinsScenery = true;
        RenderWorld world = World(new(ChunkDecorationFixture.Mixed()));
        int all = 0, twice = 0;
        var shares = new List<string>();
        for (float distance = 40; distance < 2000; distance *= 1.09f)
        {
            List<DrawnRow> rows = stage.Draw(card, new(ChunkDecorationFixture.Camera(new(256, 0, 256), distance), world, 1, null))[^2];
            int going = rows.Count(static row => BitConverter.SingleToInt32Bits(row.Words[19]) < 0), coming = rows.Count(static row => row.Words[19] > 1);
            Assert.Equal(going, coming);
            all += rows.Count - going; twice += going;
            shares.Add(System.FormattableString.Invariant($"{distance:F0} m: {going}/{rows.Count - going}"));
        }
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join(", ", shares));
        Assert.True(twice > 0);
        Assert.True(twice * 20 <= all, $"{twice} of {all}: {string.Join(", ", shares)}");
    }

    [Fact]
    public void FarPlantsGrowWhileOthersLeave()
    {
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = Card(stage);
        var request = new ViewRequest(ChunkDecorationFixture.Camera(new(256, 0, 256), 900), World(new(ChunkDecorationFixture.Mixed())), 1, null);
        List<DrawnRow> all = stage.Draw(card, request)[^2];
        card.ThinsScenery = true;
        List<DrawnRow> thinned = stage.Draw(card, request)[^2];
        Assert.InRange(thinned.Count, 1, all.Count - 1);
        int grown = 0;
        foreach (DrawnRow row in thinned)
        {
            // Every plant that stays keeps its place, its turn and its shape.
            Assert.Contains(all, other => other.IndexCount == row.IndexCount && SameShape(other, row));
            if (all.Any(other => other.IndexCount == row.IndexCount && SameShape(other, row) && Height(row) > Height(other) * 1.01f)) grown++;
        }
        Assert.True(grown > 0);

        static float Height(DrawnRow row) => row.Words[5];
        static bool SameShape(DrawnRow whole, DrawnRow thin)
        {
            if (MathF.Abs(whole.Words[12] - thin.Words[12]) + MathF.Abs(whole.Words[14] - thin.Words[14]) > .02f) return false;
            float scale = Height(thin) / Height(whole);
            return scale is > 0 and <= SceneryField.MostGrowth + .01f &&
                Enumerable.Range(0, 12).All(word => MathF.Abs(whole.Words[word] * scale - thin.Words[word]) < 5e-3f);
        }
    }

    [Fact]
    public void ACaptureComesFromTheProcessor()
    {
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = Card(stage), reference = stage.CreateReference(Assets);
        card.ScenerySelectsOnCard = null; card.SelectsOnCard = null; card.WritesFromTables = null;
        var request = new ViewRequest(ChunkDecorationFixture.Camera(new(256, 0, 256), 300), World(new(ChunkDecorationFixture.Mixed())), 1, 1);
        stage.Draw(card, request);
        Assert.True(card.Decorations!.OnCard);
        List<DrawnRow>[] expected = stage.DrawReference(reference, request), captured = stage.Draw(card, request with { Captured = true });
        Assert.False(card.Decorations.OnCard);
        for (int view = 0; view < expected.Length - 1; view++)
        {
            (List<DrawnRow> missing, List<DrawnRow> extra) = Compare(expected[view], captured[view]);
            Assert.Equal((0, 0), (missing.Count, extra.Count));
        }
        stage.Draw(card, request);
        Assert.True(card.Decorations.OnCard);
    }

    [Fact]
    public void BuildingsAndCratersTakePlantsAwayOnBothWays()
    {
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = Card(stage), reference = stage.CreateReference(Assets);
        var scenery = new ChunkDecorationSnapshot(ChunkDecorationFixture.Mixed());
        var buffer = new PresentationSnapshotBuffer();
        var world = new RenderWorld();
        SimulationSessionId match = new(1), rematch = new(2);
        RtsCamera camera = ChunkDecorationFixture.Camera(new(256, 0, 256), 900);
        Publish(1, match, [], []);
        int all = Draw();
        RenderInstance building = new(new(7, 1), new(new(380, 0, 380), Quaternion.CreateFromAxisAngle(Vector3.UnitY, .6f), new(60, 12, 40)), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World)
            { BuildingFeature = new(BuildingIds.CommandCore, BuildingPresentationState.Operational) };
        Publish(2, match, [building], []);
        int besideBuilding = Draw();
        GroundFootprint place = GroundCoverTraces.Footprint(building.Transform, 0);
        Assert.InRange(all - besideBuilding, 1, 400);
        Assert.Empty(PlantsIn(place.Contains));

        // A crater leaves trees standing.
        GroundMark crater = new(GroundMarkKind.Crater, new(330, 0, 130), Vector3.UnitY, 100, 1);
        int trees = PlantsIn(point => Vector2.Distance(point, new(330, 130)) < 59).Count(static p => p.WorldFeature.Visual is WorldVisualId.VegetationConifer or WorldVisualId.VegetationBroadleaf);
        Publish(3, match, [building], [crater]);
        int besideCrater = Draw();
        Assert.True(besideCrater < besideBuilding);
        RenderInstance[] left = PlantsIn(point => Vector2.Distance(point, new(330, 130)) < 59);
        Assert.Equal(trees, left.Count(static p => p.WorldFeature.Kind == WorldPresentationKind.Vegetation));
        Assert.True(trees > 0);

        // What has gone stays away without the building, and is back in the next match.
        Publish(4, match, [], []);
        Assert.Equal(besideCrater, Draw());
        Publish(1, rematch, [], []);
        Assert.Equal(all, Draw());

        void Publish(int tick, SimulationSessionId session, RenderInstance[] instances, GroundMark[] marks)
        {
            GroundMarkSnapshot ground = new([.. marks.GroupBy(m => ((int)MathF.Floor(m.Position.X / 64), (int)MathF.Floor(m.Position.Z / 64))).Select(g => new GroundMarkChunk(g.Key.Item1, g.Key.Item2, [.. g]))], marks.Length);
            buffer.Publish(new(new SimulationTick((ulong)tick), TimeSpan.FromMilliseconds(50 * tick), instances.Length, instances, sessionId: session) { ChunkDecorations = scenery, GroundMarks = ground });
            world.Update(buffer);
        }

        // Both ways have to show the same number of plants, however many there are.
        int Draw()
        {
            var request = new ViewRequest(camera, world, 1, null);
            int buildings = world.InstanceCount;
            List<DrawnRow> expected = stage.DrawReference(reference, request)[^2], actual = stage.Draw(card, request)[^2];
            (List<DrawnRow> missing, List<DrawnRow> extra) = Compare(expected, actual);
            Assert.True(extra.Count == 0, $"{extra.Count} extra: {Describe(extra)}");
            Assert.True(missing.Count == 0, $"{missing.Count} missing: {Describe(missing)}");
            return actual.Count - buildings;
        }

        RenderInstance[] PlantsIn(Func<Vector2, bool> contains)
        {
            var residency = new ChunkDecorationResidency();
            residency.Prepare(scenery, default, camera, new(SelectionStage.Width, SelectionStage.Height, 1), new(), Removals());
            return [.. residency.World.CurrentSnapshot!.Instances.ToArray().Where(i => contains(new(i.Transform.Position.X, i.Transform.Position.Z)))];
        }

        SceneryRemovals Removals()
        {
            var removals = new SceneryRemovals();
            removals.Observe(world.CurrentSnapshot!, scenery);
            return removals;
        }
    }

    [Fact]
    public void ThinningKeepsTheDensityAndNeverJumps()
    {
        // Share of the screen that a wood covers, compared with one that shows every plant.
        for (float pixels = 6; pixels > 1.3f; pixels *= .97f)
        {
            double covered = 0;
            const int plants = 2000;
            for (int i = 0; i < plants; i++)
            {
                float rank = (i + .5f) / plants;
                float scale = SceneryField.ScaleAt(pixels, rank, plant: true, landmark: false);
                covered += scale * scale;
                Assert.InRange(scale, 0, SceneryField.MostGrowth);
                // One percent of the way never changes a plant by more than a part of its size.
                Assert.InRange(MathF.Abs(SceneryField.ScaleAt(pixels * 1.01f, rank, true, false) - scale), 0, .25f);
            }
            if (pixels > 2.8f) Assert.InRange(covered / plants, .85, 1.25);
        }
        Assert.Equal(1, SceneryField.ScaleAt(.1f, .9f, plant: true, landmark: true));
        Assert.Equal(0, SceneryField.ScaleAt(1, 0, plant: true, landmark: false));
    }

    [Fact]
    public void TheSameSeedGivesTheSamePlants()
    {
        SceneryField first = new(new(ChunkDecorationFixture.Mixed()), new()), second = new(new(ChunkDecorationFixture.Mixed()), new());
        Assert.Equal(first.Items, second.Items);
        Assert.Equal(first.Clusters, second.Clusters);
        Assert.Equal(first.Looks.Select(static l => (l.Transform, l.Decoration)), second.Looks.Select(static l => (l.Transform, l.Decoration)));
        // Less density only leaves plants out. The others stay where they are.
        SceneryField half = new(first.Source, new() { Density = .5f });
        Assert.InRange(PlantsOf(half), PlantsOf(first) * .4, PlantsOf(first) * .6);
        Assert.Equal(first.Count - PlantsOf(first), half.Count - PlantsOf(half));
        var places = first.Items.Select(static i => i.Position).ToHashSet();
        Assert.All(half.Items, item => Assert.True(item == default || places.Contains(item.Position)));
        // Every item keeps its place in the list of the map.
        for (int chunk = 0; chunk < first.Source.Chunks.Length; chunk++)
            for (int item = 0; item < first.Source.Chunks[chunk].Instances.Length; item++)
                Assert.Equal(first.Source.Chunks[chunk].Transform(first.Source.Chunks[chunk].Instances[item]).PositionMeters, first.Items[first.PlaceOf(chunk, item)].Position);

        static int PlantsOf(SceneryField field) => field.Items.Count(i => i != default && field.Looks[(int)(i.SizeAndLook >> 16) - 1].WorldFeature.Kind == WorldPresentationKind.Vegetation);
    }

    [Fact]
    public void HalfAMillionPlantsCostTheProcessorNothing()
    {
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = Card(stage);
        const int side = 18, plants = 1_000_000;
        var scenery = new ChunkDecorationSnapshot(ChunkDecorationFixture.Generate(plants, side));
        Assert.True(scenery.InstanceCount >= 500_000, $"Only {scenery.InstanceCount} plants were placed.");
        RenderWorld world = World(scenery);
        Vector3 middle = new(side * 128, 0, side * 128);
        var samples = new List<double>();
        for (int picture = 0; picture < 6; picture++)
        {
            RtsCamera camera = ChunkDecorationFixture.Camera(middle + new Vector3(picture * 20, 0, 0), 4000);
            double before = card.SelectionMilliseconds;
            stage.Select(card, new(camera, world, 1, picture * .05, Casters: 1000));
            if (picture > 1) samples.Add(card.SelectionMilliseconds - before);
            if (picture > 1) Assert.True(card.SubmissionMetrics.FrameUploadBytes < 4096);
        }
        ChunkDecorationDiagnostics diagnostics = card.DecorationDiagnostics;
        Assert.InRange(diagnostics.Render.VisibleInstances, 150_000, scenery.InstanceCount);
        Assert.InRange(diagnostics.Render.RuntimeMeshInstances, 150_000, ScenerySelector.MainRows);
        Assert.InRange(diagnostics.Shadow.RuntimeMeshInstances, 0, 4000);
        // Few calls, however many meshes the scenery uses.
        Assert.InRange(diagnostics.Render.DrawCalls, 1, 4);
        // Generous for a busy machine. The measured values are in the decision record.
        string times = string.Join(", ", samples.Select(static s => s.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)));
        Assert.True(samples.Min() < 2, $"Preparing took {times} ms.");
        TestContext.Current.TestOutputHelper?.WriteLine($"{scenery.InstanceCount} plants, {diagnostics.Render.VisibleInstances} visible, preparation {times} ms, recording {diagnostics.SubmissionMilliseconds:F3} ms, {diagnostics.ResidentInstanceBytes / 1024 / 1024} MiB");
    }

    internal static SimpleInstanceRenderer Card(SelectionStage stage)
    {
        SimpleInstanceRenderer renderer = stage.CreateRenderer(Assets);
        renderer.ScenerySelectsOnCard = true;
        renderer.ThinsScenery = false;
        return renderer;
    }

    internal static string Describe(List<DrawnRow> rows) => string.Join(" | ", rows.Take(3).Select(static r => $"{r.IndexCount}: {string.Join(' ', r.Words)}"));

    private static RenderWorld World(ChunkDecorationSnapshot scenery) => ChunkDecorationFixture.World(scenery);

    /// <summary>Finds a partner for every row. The numbers of the materials differ between two devices.</summary>
    internal static (List<DrawnRow> Missing, List<DrawnRow> Extra) Compare(List<DrawnRow> expected, List<DrawnRow> actual)
    {
        var open = actual.GroupBy(Cell).ToDictionary(static g => g.Key, static g => g.ToList());
        var missing = new List<DrawnRow>();
        foreach (DrawnRow row in expected)
        {
            (int x, int z, int indices) = Cell(row);
            bool found = false;
            for (int near = 0; near < 9 && !found; near++)
            {
                if (!open.TryGetValue((x + near % 3 - 1, z + near / 3 - 1, indices), out List<DrawnRow>? rows)) continue;
                int index = rows.FindIndex(other => Same(row, other));
                if (index >= 0) { rows.RemoveAt(index); found = true; }
            }
            if (!found) missing.Add(row);
        }
        return (missing, [.. open.Values.SelectMany(static rows => rows)]);

        static (int, int, int) Cell(DrawnRow row) => ((int)MathF.Floor(row.Words[12]), (int)MathF.Floor(row.Words[14]), row.IndexCount);

        static bool Same(DrawnRow left, DrawnRow right)
        {
            bool instance = left.Words.Length == 28;
            for (int word = 0; word < left.Words.Length; word++)
                if (instance && word == MaterialWord) continue;
                else if (!(MathF.Abs(left.Words[word] - right.Words[word]) <= (word < 32 && word % 16 >= 12 && (!instance || word < 16) ? 5e-3f : 2e-3f))) return false;
            return true;
        }
    }
}
