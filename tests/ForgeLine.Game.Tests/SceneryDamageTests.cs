using System.Diagnostics;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;
using static ForgeLine.Game.DirectorateContent;

namespace ForgeLine.Game.Tests;

public sealed class SceneryDamageTests
{
    private static readonly PlayerId Blue = new(1);
    private static readonly FactionId Seeing = new(1), Blind = new(2);

    [Fact]
    public void ATankLeavesALaneThroughAGardenThatStays()
    {
        using var town = Garden();
        EntityId tank = Drive(town, UnitIds.MainBattleTank, 30);
        int hedges = town.Around(static spot => spot.Kind == CoverKind.Hedge).Length, fences = town.Around(static spot => spot.Kind == CoverKind.Fence).Length;
        Assert.True(hedges > 0 && fences > 0);
        town.Run(300);
        SceneryDamage scenery = town.Match.Services.Scenery;
        Assert.InRange(town.Position(tank).X - town.Ground(new(40, 0, 30)).X, 20, 80);
        Vector2 lane = At(town, new(40, 0, 30)), beside = At(town, new(40, 0, 42));
        Assert.Equal(SceneryBreak.Crushed, scenery.At(lane).Breaks);
        Assert.True(scenery.At(lane).Toward.X > .9f);
        Assert.Equal(SceneryBreak.None, scenery.At(beside).Breaks);

        // The hedge and the fence in the lane are gone as cover, those beside it are not.
        CoverSpot[] left = town.Around(static spot => spot.Kind is CoverKind.Hedge or CoverKind.Fence);
        Assert.True(left.Length < hedges + fences);
        Assert.Contains(left, static spot => spot.Kind == CoverKind.Hedge);
        Assert.DoesNotContain(left, spot => MathF.Abs(spot.Position.Z - lane.Y) < 2 && MathF.Abs(spot.Position.X - lane.X) < 12);

        SceneryBreakSnapshot known = town.Match.Services.SceneryKnowledge.Capture(Seeing);
        town.Run(12_000);
        Assert.Equal(SceneryBreak.Crushed, scenery.At(lane).Breaks);
        Assert.Equal(known.Chunks.Sum(Count), town.Match.Services.SceneryKnowledge.Capture(Seeing).Chunks.Sum(Count));
    }

    [Fact]
    public void WheelsAndFeetLeaveTheGardenAlone()
    {
        using var town = Garden();
        Drive(town, UnitIds.CargoTruck, 30);
        Drive(town, UnitIds.RifleSquad, 42);
        town.Run(200);
        Assert.Equal(0, town.Match.Services.Scenery.ChunkCount);
        Assert.False(town.Match.Services.SceneryKnowledge.HasKnownBreaks);
        Assert.Same(SceneryBreakSnapshot.Empty, town.Match.Services.SceneryKnowledge.Capture(Seeing));
    }

    [Fact]
    public void AShellClearsACircleAndABulletDoesNot()
    {
        using var town = new SolidObstacleTests.Town("house_cottage", 0, reach: 8);
        town.Run(1);
        SceneryDamage scenery = town.Match.Services.Scenery;
        void Impact(WeaponId weapon, Vector3 offset, float height = 0)
        {
            CombatRuntime combat = town.Match.Services.CombatRuntime;
            combat.RecordImpact(default, default, default, weapon, town.Ground(offset) + Vector3.UnitY * height);
            scenery.Explode(combat.Events[^1], town.Match.Services.Weapons, town.Match.Services.ArtilleryWeapons, town.Match.Terrain);
        }
        Impact(WeaponIds.Rifle, new(-60, 0, 40));
        Impact(WeaponIds.MobileArtillery, new(-60, 0, 40), 20);
        Assert.Equal(0, scenery.ChunkCount);

        Impact(WeaponIds.MobileArtillery, new(60, 0, 40));
        Assert.True(town.Match.Services.ArtilleryWeapons.TryGet(WeaponIds.MobileArtillery, out ArtilleryWeaponDefinition? gun));
        float radius = gun!.AreaRadiusMeters;
        Assert.Equal(SceneryBreak.Blasted, scenery.At(At(town, new(60, 0, 40))).Breaks);
        SceneryBreakPlace edge = scenery.At(At(town, new(60 + radius * .5f, 0, 40)));
        Assert.Equal(SceneryBreak.Blasted, edge.Breaks);
        // Things fall away from the burst.
        Assert.True(edge.Toward.X > .8f);
        Assert.Equal(SceneryBreak.None, scenery.At(At(town, new(60 + radius, 0, 40))).Breaks);
    }

    [Fact]
    public void ASideKnowsOnlyWhatItHasSeen()
    {
        var sight = new FactionIntelligenceStore(new IntelligenceGridSettings { CellSizeMeters = 8 });
        var scenery = new SceneryDamage();
        var knowledge = new SceneryKnowledge(scenery, sight, [Seeing, Blind]);
        var place = new Vector2(300, 300);
        sight.BeginTick(new(1));
        sight.MarkVisibleCircle(Seeing, new(place.X, 0, place.Y), 40);
        scenery.Begin(); scenery.Explode(place, 6);
        knowledge.Execute(Context(1)); scenery.Begin(); knowledge.Execute(Context(2));
        SceneryBreakSnapshot seen = knowledge.Capture(Seeing);
        Assert.NotEmpty(seen.Witnessed);
        Assert.Equal(SceneryBreak.Blasted, At(seen, place).Breaks);
        Assert.Same(SceneryBreakSnapshot.Empty, knowledge.Capture(Blind));

        // Later somebody looks there: the trees lie already.
        sight.BeginTick(new(100));
        sight.MarkVisibleCircle(Blind, new(place.X, 0, place.Y), 40);
        for (ulong tick = 100; tick < 110; tick++) knowledge.Execute(Context(tick));
        SceneryBreakSnapshot late = knowledge.Capture(Blind);
        Assert.Empty(late.Witnessed);
        Assert.Equal(seen.Chunks.Sum(Count), late.Chunks.Sum(Count));
        Assert.Throws<ArgumentOutOfRangeException>(() => knowledge.Capture(new(9)));
    }

    [Fact]
    public void TheSameBreaksGiveTheSameStateOnBothSidesOfZero()
    {
        static SceneryDamage Break()
        {
            var scenery = new SceneryDamage();
            for (int i = -400; i < 400; i++) scenery.Cross(new(i, i * .3f), new(10, 3));
            scenery.Explode(new(-1, -1), 12);
            return scenery;
        }
        SceneryDamage one = Break(), two = Break();
        Assert.Equal(one.CaptureAuthoritative().Select(static chunk => Convert.ToHexString([.. chunk.Crushed, .. chunk.Blasted, .. chunk.Turns])),
            two.CaptureAuthoritative().Select(static chunk => Convert.ToHexString([.. chunk.Crushed, .. chunk.Blasted, .. chunk.Turns])));
        Assert.Equal(SceneryBreak.Crushed | SceneryBreak.Blasted, one.At(new(-1, -.3f)).Breaks);
        Assert.Equal(SceneryBreak.Crushed, one.At(new(-300, -90)).Breaks);
        Assert.Equal(SceneryBreak.None, one.At(new(-300, 90)).Breaks);
        for (int cell = 0; cell < SceneryBreakChunk.Cells; cell += 37)
            Assert.Equal((new ChunkCoordinate(-2, 3), cell), SceneryBreakChunk.At(SceneryBreakChunk.Middle(new(-2, 3), cell)));
    }

    [Fact]
    public void AWholeMapFitsIntoTwoMebibytes()
    {
        var sight = new FactionIntelligenceStore(new IntelligenceGridSettings { CellSizeMeters = 32 });
        var scenery = new SceneryDamage();
        var knowledge = new SceneryKnowledge(scenery, sight, [Seeing, Blind]);
        sight.BeginTick(new(8));
        foreach (FactionId faction in (FactionId[])[Seeing, Blind]) sight.MarkVisibleCircle(faction, new(2048, 0, 2048), 3000);
        for (float z = 128; z < 4096; z += 256) for (float x = 128; x < 4096; x += 256) scenery.Explode(new(x, z), 9);
        knowledge.Execute(Context(8));
        Assert.Equal(256, scenery.ChunkCount);
        Assert.Equal(256, knowledge.Capture(Blind).Chunks.Count);
        Assert.InRange(knowledge.StoredBytes, 1, 2 * 1024 * 1024 - 1);
        Assert.InRange(knowledge.Capture(Blind).Witnessed.Count, 1, SceneryKnowledge.MaximumFresh);
    }

    [Fact]
    public void EightyTanksInAForestStayCheap()
    {
        var sight = new FactionIntelligenceStore(new IntelligenceGridSettings { CellSizeMeters = 16 });
        var scenery = new SceneryDamage();
        var knowledge = new SceneryKnowledge(scenery, sight, [Seeing, Blind]);
        sight.BeginTick(new(1));
        sight.MarkVisibleCircle(Seeing, new(600, 0, 600), 900);
        const int ticks = 1_200;
        long best = long.MaxValue;
        long start = Stopwatch.GetTimestamp(), part = start;
        for (int tick = 1; tick <= ticks; tick++)
        {
            scenery.Begin();
            for (int tank = 0; tank < 80; tank++) scenery.Cross(new(200 + tick * .6f, 200 + tank * 9), new(12, 0));
            knowledge.Execute(Context((ulong)tick));
            // The quickest of several stretches, so that a busy machine does not decide.
            if (tick % 200 != 0) continue;
            best = Math.Min(best, Stopwatch.GetTimestamp() - part); part = Stopwatch.GetTimestamp();
        }
        double each = best * 1000d / Stopwatch.Frequency / 200;
        TestContext.Current.TestOutputHelper?.WriteLine($"{each:0.000} ms per tick for 80 tanks");
        Assert.InRange(each, 0, 1);
    }

    [Fact]
    public void EveryObjectBreaksTheWayItShould()
    {
        (SceneryFate, SceneryFate) Fates(string model, ushort scale = 1000)
        {
            var item = new SettlementObject(SettlementCatalog.IndexOf(model), 50_000, 0, 50_000, 0, scale, 255);
            return (SceneryFates.Of(item, static _ => new(SceneryBreak.Crushed, 0)).Fate, SceneryFates.Of(item, static _ => new(SceneryBreak.Blasted, 0)).Fate);
        }
        Assert.Equal((SceneryFate.Fallen, SceneryFate.Gone), Fates("fence_timber"));
        Assert.Equal((SceneryFate.Fallen, SceneryFate.Fallen), Fates("street_lamp"));
        Assert.Equal((SceneryFate.Flattened, SceneryFate.Burnt), Fates("car_sedan"));
        Assert.Equal((SceneryFate.Stands, SceneryFate.Burnt), Fates("lorry"));
        Assert.Equal((SceneryFate.Stands, SceneryFate.Stands), Fates("container"));
        Assert.Equal((SceneryFate.Stands, SceneryFate.Stands), Fates("house_cottage"));
        Assert.Equal(SceneryFate.Fallen, SceneryFates.OfTree(SceneryBreak.Crushed, 5, true));
        Assert.Equal(SceneryFate.Stands, SceneryFates.OfTree(SceneryBreak.Crushed, 18, true));
        Assert.Equal(SceneryFate.Stump, SceneryFates.OfTree(SceneryBreak.Crushed | SceneryBreak.Blasted, 18, true));
        Assert.Equal(SceneryFate.Trunk, SceneryFates.OfTree(SceneryBreak.Blasted, 18, false));
    }

    private static SolidObstacleTests.Town Garden() => new("house_cottage", 0, 8, null,
        ("hedge", new(40, 30), 9000), ("hedge", new(40, 42), 9000), ("fence_stone", new(46, 30), 9000), ("fence_stone", new(46, 42), 9000));

    private static EntityId Drive(SolidObstacleTests.Town town, UnitId kind, float z)
    {
        EntityId unit = town.Unit(kind, Blue, new(15, 0, z));
        town.Run(1);
        town.Entities.AddComponent(unit, new MovementOrder(Blue, town.Ground(new(90, 0, z)), town.Match.Simulation.CurrentTick, town.Match.Simulation.CurrentTick));
        return unit;
    }

    private static Vector2 At(SolidObstacleTests.Town town, Vector3 offset) { Vector3 place = town.Ground(offset); return new(place.X, place.Z); }

    private static SceneryBreakPlace At(SceneryBreakSnapshot known, Vector2 place)
    {
        (ChunkCoordinate chunk, int cell) = SceneryBreakChunk.At(place);
        return known.Chunks.Single(item => item.Coordinate == chunk)[cell];
    }

    private static int Count(SceneryBreakChunk chunk) => Enumerable.Range(0, SceneryBreakChunk.Cells).Count(cell => chunk[cell].Breaks != 0);
    private static SimulationContext Context(ulong tick) => SimulationContext.ForObservation(new EntityRegistry(), new(tick), TimeSpan.FromMilliseconds(50));
}
