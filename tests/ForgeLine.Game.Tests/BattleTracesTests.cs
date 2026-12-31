using System.Diagnostics;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;
using static ForgeLine.Game.DirectorateContent;

namespace ForgeLine.Game.Tests;

public sealed class BattleTracesTests
{
    private static readonly FactionId Seeing = new(1), Blind = new(2);
    private static readonly Vector3 Place = new(1536, 0, 1536);

    [Fact]
    public void ASideFindsACraterWhenItLooksThere()
    {
        var field = new Field();
        field.See(Seeing, 1);
        field.Combat.RecordImpact(default, default, default, WeaponIds.MobileArtillery, Place);
        field.Traces.Execute(field.Context(1));
        GroundMark crater = Assert.Single(field.Known(Seeing));
        Assert.Equal((GroundMarkKind.Crater, 5f), (crater.Kind, crater.RadiusMeters));
        Assert.True(field.Terrain.TrySampleHeight(Place.X, Place.Z, out float ground));
        Assert.Equal(ground, crater.Position.Y);
        Assert.Empty(field.Known(Blind));
        Assert.True(field.Traces.HasTraces);

        field.See(Blind, 80);
        field.Traces.Execute(field.Context(80));
        Assert.Equal(crater, Assert.Single(field.Known(Blind)));
        Assert.Throws<ArgumentOutOfRangeException>(() => field.Traces.Of(new(9)));
    }

    [Fact]
    public void EveryWeaponLeavesItsOwnTrace()
    {
        static (GroundMarkKind, float)? Of(WeaponId weapon, bool hits = false) =>
            BattleTraces.ImpactOf(new(new(1), CombatEventType.Impact, default, hits ? new EntityId(3, 1) : default, default, weapon, default, 0)) is { } mark ? (mark.Kind, mark.Radius) : null;
        Assert.Null(Of(WeaponIds.Rifle));
        // Three sizes of craters.
        Assert.Equal((GroundMarkKind.Crater, 2.2f), Of(WeaponIds.Mortar));
        Assert.Equal((GroundMarkKind.Crater, 3.3f), Of(WeaponIds.AntiTankMissile));
        Assert.Equal((GroundMarkKind.Crater, 5f), Of(WeaponIds.MobileArtillery));
        Assert.Equal((GroundMarkKind.Scorch, 2.2f), Of(WeaponIds.AntiTankMissile, hits: true));
        Assert.Equal((GroundMarkKind.Scorch, 2.2f), Of(WeaponIds.MainBattleCannon));
        Assert.Equal((GroundMarkKind.Scorch, 1.3f), Of(WeaponIds.HandGrenade));
    }

    [Fact]
    public void ABurstAboveTheGroundLeavesNothing()
    {
        var field = new Field();
        field.See(Seeing, 1);
        field.Terrain.TrySampleHeight(Place.X, Place.Z, out float ground);
        field.Combat.RecordImpact(default, default, default, WeaponIds.MobileArtillery, Place with { Y = ground + 9 });
        field.Combat.RecordImpact(default, default, default, WeaponIds.MobileArtillery, new(-9_000, 0, -9_000));
        field.Traces.Execute(field.Context(1));
        Assert.False(field.Traces.HasTraces);
    }

    [Fact]
    public void ALongFightLeavesAFixedNumberOfThingsBehind()
    {
        var field = new Field();
        EntityId squad = field.Entities.CreateEntity();
        field.Entities.AddComponent(squad, new UnitIdentity(UnitIds.RifleSquad, Seeing));
        field.Entities.AddComponent(squad, new WorldTransform(Place, Quaternion.Identity, Vector3.One));
        EntityId tank = field.Entities.CreateEntity();
        field.Entities.AddComponent(tank, new UnitIdentity(UnitIds.MainBattleTank, Seeing));
        field.Entities.AddComponent(tank, new WorldTransform(Place + new Vector3(60, 0, 0), Quaternion.Identity, Vector3.One));
        for (ulong tick = 1; tick <= 400; tick++)
        {
            field.See(Seeing, tick);
            field.Combat.BeginTick(new(tick));
            field.Combat.RecordShot(squad, default, WeaponIds.Rifle, Place, 1);
            field.Combat.RecordShot(tank, default, WeaponIds.MainBattleCannon, Place, 1);
            field.Traces.Execute(field.Context(tick));
            if (tick == BattleTraces.ShotsPerLitter - 1) Assert.Empty(field.Known(Seeing));
        }
        GroundMark[] things = field.Known(Seeing);
        Assert.InRange(things.Length, 2, BattleTraces.MaximumLitterPerSquare);
        Assert.All(things, static mark => Assert.Equal((GroundMarkKind.Litter, 0), (mark.Kind, mark.Variant)));
        Assert.All(things, static mark => Assert.InRange(Vector3.Distance(mark.Position with { Y = 0 }, Place), 0, 4));
    }

    [Fact]
    public void ALostTankBurnsTheGroundAndASquadLeavesItsEquipment()
    {
        var field = new Field();
        field.See(Seeing, 5);
        field.Lose(UnitIds.MainBattleTank, Place, 5);
        field.Lose(UnitIds.RifleSquad, Place + new Vector3(30, 0, 0), 5);
        // An older wreck has left its traces before.
        field.Lose(UnitIds.LightTank, Place + new Vector3(-30, 0, 0), 2);
        field.Traces.Execute(field.Context(5));
        GroundMark[] marks = field.Known(Seeing);
        Assert.Equal([(GroundMarkKind.Burnt, 0), (GroundMarkKind.Litter, 2), (GroundMarkKind.Litter, 3)],
            marks.Select(static mark => (mark.Kind, (int)mark.Variant)).Order());
        Assert.DoesNotContain(marks, static mark => mark.Position.X < Place.X - 12);
    }

    [Fact]
    public void ALongBarrageStaysCheapAndWithinItsLimits()
    {
        var field = new Field();
        const int ticks = 1_000;
        long best = long.MaxValue, part = Stopwatch.GetTimestamp();
        for (ulong tick = 1; tick <= ticks; tick++)
        {
            field.Combat.BeginTick(new(tick));
            for (uint i = 0; i < 16; i++)
                field.Combat.RecordImpact(default, default, default, WeaponIds.MobileArtillery, Place + new Vector3(((uint)tick * 7919 + i * 104729) % 900 - 450f, 0, ((uint)tick * 6101 + i * 15485863) % 900 - 450f));
            field.Traces.Execute(field.Context(tick));
            if (tick % 200 != 0) continue;
            // The quickest of several stretches, so that a busy machine does not decide.
            best = Math.Min(best, Stopwatch.GetTimestamp() - part); part = Stopwatch.GetTimestamp();
        }
        TestContext.Current.TestOutputHelper?.WriteLine($"{best * 1000d / Stopwatch.Frequency / 200:0.000} ms per tick for 16 shells");
        Assert.InRange(best * 1000d / Stopwatch.Frequency / 200, 0, 1);
        Assert.Empty(field.Known(Blind));
        field.See(Blind, 2_000, 900);
        field.Traces.Execute(field.Context(2_000));
        Assert.InRange(field.Known(Blind).Length, 100, BattleTraces.MaximumUnseen);
    }

    private sealed class Field
    {
        private readonly FactionIntelligenceStore _sight = new(new IntelligenceGridSettings { CellSizeMeters = 16 });
        internal CombatRuntime Combat { get; } = new();
        internal EntityRegistry Entities { get; } = new();
        internal TerrainWorld Terrain { get; } = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        internal BattleTraces Traces { get; }

        internal Field()
        {
            Combat.BeginTick(new(1));
            Traces = new(Combat, _sight, Terrain, [Seeing, Blind]);
        }

        internal void See(FactionId side, ulong tick, float radius = 80) { _sight.BeginTick(new(tick)); _sight.MarkVisibleCircle(side, Place, radius); Combat.BeginTick(new(tick)); }
        internal GroundMark[] Known(FactionId side) => [.. Traces.Of(side).Capture().Chunks.SelectMany(static chunk => chunk.Marks.ToArray())];
        internal SimulationContext Context(ulong tick) => SimulationContext.ForObservation(Entities, new(tick), TimeSpan.FromMilliseconds(50));

        internal void Lose(UnitId unit, Vector3 place, ulong tick)
        {
            EntityId wreck = Entities.CreateEntity();
            Entities.AddComponent(wreck, new WorldTransform(place, Quaternion.Identity, Vector3.One));
            Entities.AddComponent(wreck, new UnitWreckPresentationIdentity(unit, Seeing) { DestroyedTick = tick });
            Combat.RecordDestruction(new(wreck, default, default, default, true));
        }
    }
}
