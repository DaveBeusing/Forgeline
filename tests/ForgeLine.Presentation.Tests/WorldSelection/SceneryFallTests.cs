using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Presentation.Tests.WorldSelection;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

/// <summary>What vehicles and shells have broken falls once, stays there and looks the same on both ways to choose the scenery.</summary>
[Collection("Native scene output")]
public sealed class SceneryFallTests
{
    private static readonly FactionId Blue = new(1), Red = new(2);
    private static readonly string[] Things = ["hedge", "fence_timber", "car_sedan", "bus", "street_lamp", "tree_summer", "tree_poplar"];

    [Fact]
    public void AnArchFallsWithEitherSectionOfItsBridgeAndTheOthersStand()
    {
        ChunkDecorationSnapshot scenery = ChunkDecorationFixture.Settlement(new([.. Enumerable.Range(0, 3).Select(static arch =>
            new SettlementObject(SettlementCatalog.IndexOf(PlaceRailways.ArchModel), 65_000 + arch * 128_000, 0, 60_000, 0, 1000, 255))], [], [], [], [], null));
        foreach (int fallen in (ReadOnlySpan<int>)[0, 1, 4])
        {
            var removals = new SceneryRemovals();
            removals.Observe(Look(1, null), scenery);
            Assert.Empty(removals.Gone);
            removals.Observe(Look(2, fallen), scenery);
            (int chunk, int item) = Assert.Single(removals.Gone);
            Assert.Equal(65_000 + fallen / 2 * 128_000, scenery.Chunks[chunk].Coordinate.X * 256_000 + scenery.Chunks[chunk].Instances[item].LocalXMillimeters);
            removals.Observe(Look(3, null), scenery);
            Assert.Single(removals.Gone);
        }

        PresentationSnapshot Look(ulong tick, int? fallen) => new(new(tick), TimeSpan.FromMilliseconds(50), 0,
            [.. Enumerable.Range(0, 6).Select(section => new RenderInstance(new((uint)section + 1, 1), new(new(33 + section * 64, 0, 60), Quaternion.CreateFromYawPitchRoll(MathF.PI / 2, 0, 0), new(26, 4, 64)),
                new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World, (uint)section + 1,
                InfrastructureFeature: new(InfrastructurePresentationKind.RoadBridge, section == fallen ? InfrastructurePresentationState.Disabled : InfrastructurePresentationState.Operational)))],
            sessionId: new(1)) { ChunkDecorations = scenery, SceneryBreaks = SceneryBreakSnapshot.Empty with { Faction = Blue } };
    }

    [Fact]
    public void AWitnessedFenceFallsOnceAndStays()
    {
        var battle = new Battle();
        var removals = new SceneryRemovals();
        removals.Observe(battle.Look(1), Battle.Scenery);
        battle.Drive(2, new(70, 40), new(1, 0));
        removals.Observe(battle.Look(2), Battle.Scenery);
        (int chunk, int item) = Battle.Item("fence_timber", 0);
        Assert.Equal((SceneryFate.Fallen, 0f), (removals.RestOf(chunk, item).Fate, removals.RestOf(chunk, item).Angle));
        Assert.Equal(1, removals.FallCount);
        object shown = removals.State;

        float before = 0;
        for (int tick = 3; tick < 30; tick++)
        {
            removals.Advance(tick, .05);
            float angle = removals.RestOf(chunk, item).Angle;
            Assert.InRange(angle, before, 1.6f);
            before = angle;
        }
        Assert.NotSame(shown, removals.State);
        Assert.InRange(before, 1.45f, 1.6f);
        Assert.Equal(0, removals.FallCount);
        Assert.Equal(removals.RestOf(chunk, item).Tilt, removals.RestOf(chunk, item).EarlierTilt);
        Assert.False(removals.Advance(31, .05));

        // Whoever begins to look later sees it lying there.
        var late = new SceneryRemovals();
        late.Observe(battle.Look(40), Battle.Scenery);
        Assert.Equal(0, late.FallCount);
        Assert.Equal(removals.RestOf(chunk, item), late.RestOf(chunk, item));
    }

    [Fact]
    public void ASideThatHasSeenNothingKeepsItsGarden()
    {
        var battle = new Battle();
        var removals = new SceneryRemovals();
        battle.Explode(1, new(45, 40), 12);
        removals.Observe(battle.Look(1, Red), Battle.Scenery);
        Assert.Empty(removals.Broken);
        Assert.Empty(removals.Gone);
        removals.Observe(battle.Look(2, Blue), Battle.Scenery);
        Assert.NotEmpty(removals.Gone);
        // Another observer starts again with what that side knows.
        removals.Observe(battle.Look(3, Red), Battle.Scenery);
        Assert.Empty(removals.Gone);
    }

    [Fact]
    public void ShellsLeaveStumpsTrunksAndBurntCars()
    {
        var battle = new Battle();
        var removals = new SceneryRemovals();
        for (int thing = 0; thing < Things.Length; thing++) battle.Explode(1, new(45 + thing * 25, 40), 5);
        removals.Observe(battle.Look(1), Battle.Scenery);
        SceneryRest Of(string name) => Battle.Item(name, 0) is var (chunk, item) ? removals.RestOf(chunk, item) : default;
        Assert.True(Battle.Item("hedge", 0) is var hedge && removals.Contains(hedge.Chunk, hedge.Item));
        Assert.Equal(SceneryFate.Burnt, Of("car_sedan").Fate);
        Assert.Equal(SceneryFate.Fallen, Of("street_lamp").Fate);
        Assert.Contains(Of("tree_summer").Fate, new[] { SceneryFate.Stump, SceneryFate.Trunk });

        var residency = new ChunkDecorationResidency();
        residency.Prepare(Battle.Scenery, new(1), ChunkDecorationFixture.Camera(new(120, 0, 60), 300), new(1280, 720, 1), new(), removals);
        string[] assets = [.. residency.World.CurrentSnapshot!.Instances.ToArray().Select(static item => item.Decoration.MeshAssetId!)];
        Assert.Contains(SettlementCatalog.AssetPrefix + "car_burnt", assets);
        Assert.Contains(assets, static asset => asset.StartsWith(ForestCatalog.AssetPrefix + "stump", StringComparison.Ordinal) || asset.StartsWith(ForestCatalog.AssetPrefix + "dead", StringComparison.Ordinal));
        // The bus keeps its own shape and turns black.
        Assert.Contains(residency.World.CurrentSnapshot.Instances.ToArray(), static item => item.Decoration.MeshAssetId == SettlementCatalog.AssetPrefix + "bus" && item.Decoration.Tint < .2f);
    }

    [Fact]
    public void KeptShadowsFollowManyFallsWithFewChanges()
    {
        var battle = new Battle();
        var removals = new SceneryRemovals();
        removals.Observe(battle.Look(1), Battle.Scenery);
        var states = new HashSet<object>(ReferenceEqualityComparer.Instance);
        for (int tick = 2; tick < 62; tick++)
        {
            battle.Drive(tick, new(30 + tick * 3, 40), new(1, 0));
            removals.Observe(battle.Look(tick), Battle.Scenery);
            removals.Advance(tick, .05);
            states.Add(removals.ShadowState);
        }
        Assert.InRange(states.Count, 2, 8);
    }

    [Fact]
    public void TheGraphicsCardLaysTheSameThingsAsTheProcessor()
    {
        using var stage = new SelectionStage();
        using SimpleInstanceRenderer card = SceneryOnCardTests.Card(stage), reference = stage.CreateReference(CardSelectionTests.Assets.Value);
        var battle = new Battle();
        var world = new RenderWorld();
        RtsCamera camera = ChunkDecorationFixture.Camera(new(120, 0, 60), 260);
        world.Replace(battle.Look(1));
        Compare(0);
        battle.Drive(2, new(45, 40), new(1, 0)); battle.Drive(2, new(70, 40), new(.6f, .8f)); battle.Drive(2, new(95, 40), new(0, 1)); battle.Drive(2, new(145, 40), new(-1, 0));
        for (int thing = 0; thing < Things.Length; thing++) battle.Explode(2, new(45 + thing * 25, 80), 6);
        world.Replace(battle.Look(2)); Compare(.1);
        world.Replace(battle.Look(12)); Compare(.6);
        world.Replace(battle.Look(80)); Compare(4);
        // The next match begins with everything in its place.
        world.Replace(new Battle().Look(1, session: 2)); Compare(5);

        void Compare(double seconds)
        {
            var request = new ViewRequest(camera, world, 1, seconds);
            List<DrawnRow> expected = stage.DrawReference(reference, request)[^2], actual = stage.Draw(card, request)[^2];
            Assert.True(card.Decorations!.OnCard);
            Assert.False(reference.Decorations!.OnCard);
            (List<DrawnRow> missing, List<DrawnRow> extra) = SceneryOnCardTests.Compare(expected, actual);
            Assert.True(missing.Count == 0 && extra.Count == 0, $"At {seconds}: {missing.Count} missing: {SceneryOnCardTests.Describe(missing)}; {extra.Count} extra: {SceneryOnCardTests.Describe(extra)}");
        }
    }

    /// <summary>Two rows with one of every thing, on ground that only one side sees.</summary>
    private sealed class Battle
    {
        private static readonly ChunkDecorationSnapshot s_scenery = ChunkDecorationFixture.Settlement(new([.. Enumerable.Range(0, 2).SelectMany(static row =>
            Things.Select((name, index) => new SettlementObject(SettlementCatalog.IndexOf(name), 45_000 + index * 25_000, 0, 40_000 + row * 40_000, (ushort)(index * 1700), 1000, 255)))], [], [], [], [], null));
        private readonly SceneryDamage _damage = new();
        private readonly FactionIntelligenceStore _sight = new(new IntelligenceGridSettings { CellSizeMeters = 16 });
        private readonly SceneryKnowledge _knowledge;

        internal Battle() => _knowledge = new(_damage, _sight, [Blue, Red]);
        internal static ChunkDecorationSnapshot Scenery => s_scenery;

        internal void Drive(int tick, Vector2 place, Vector2 toward) => Do(tick, () => _damage.Cross(place, toward * 8));
        internal void Explode(int tick, Vector2 place, float radius) => Do(tick, () => _damage.Explode(place, radius));

        internal PresentationSnapshot Look(int tick, FactionId? side = null, ulong session = 1) =>
            new(new((ulong)tick), TimeSpan.FromMilliseconds(50), 0, [], sessionId: new(session)) { ChunkDecorations = s_scenery, SceneryBreaks = _knowledge.Capture(side ?? Blue) };

        internal static (int Chunk, int Item) Item(string name, int row)
        {
            ulong identity = SettlementDecoration.BuildingIdentity(row * Things.Length + Array.IndexOf(Things, name));
            for (int chunk = 0; chunk < s_scenery.Chunks.Length; chunk++)
            {
                int item = Array.FindIndex(s_scenery.Chunks[chunk].Instances, instance => instance.StableId == identity);
                if (item >= 0) return (chunk, item);
            }
            throw new InvalidOperationException("No such thing.");
        }

        private void Do(int tick, Action change)
        {
            _sight.BeginTick(new((ulong)tick));
            _sight.MarkVisibleCircle(Blue, new(128, 0, 64), 400);
            _damage.Begin();
            change();
            _knowledge.Execute(SimulationContext.ForObservation(new EntityRegistry(), new((ulong)tick), TimeSpan.FromMilliseconds(50)));
            // Knowledge is handed out in every second tick.
            _damage.Begin();
            _knowledge.Execute(SimulationContext.ForObservation(new EntityRegistry(), new((ulong)(tick + (tick & 1))), TimeSpan.FromMilliseconds(50)));
        }
    }
}
