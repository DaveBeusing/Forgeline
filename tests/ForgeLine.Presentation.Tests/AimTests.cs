using System.Globalization;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class AimTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    /// <summary>The words beside the pointer must be right, so every case is fired in the simulation and compared.</summary>
    [Theory]
    [InlineData(1, 1, 0)]
    [InlineData(1, 1, 90)]
    [InlineData(1, 1, 180)]
    [InlineData(1, 3, 90)]
    [InlineData(3, 6, 0)]
    [InlineData(3, 1, 0)]
    [InlineData(3, 1, 180)]
    [InlineData(6, 6, 0)]
    [InlineData(6, 6, 0, true)]
    [InlineData(3, 6, 0, true)]
    public void TheForecastIsWhatTheSimulationDoes(int shooter, int enemy, float yaw, bool trench = false)
    {
        using var scene = new FireStatusTests.Scene();
        EntityRegistry entities = scene.Match.Simulation.Entities;
        EntityId unit = scene.Unit(Kind(shooter), Blue, new(-15, 0, 50)), target = scene.Unit(Kind(enemy), Red, new(35, 0, 50));
        entities.SetComponent(target, entities.GetComponent<WorldTransform>(target) with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (yaw - 90) * MathF.PI / 180) });
        if (trench)
        {
            EntityId ditch = entities.CreateEntity();
            entities.AddComponent(ditch, new Fortification(FortificationKind.Trench));
            entities.AddComponent(ditch, new WorldTransform(entities.GetComponent<WorldTransform>(target).Position, Quaternion.Identity, Vector3.One));
            entities.AddComponent(ditch, new SpatialPresence(new(4, 1, 1.5f), default));
            entities.AddComponent(ditch, new CompletedBuilding(BuildingIds.Trench, Red, default));
        }
        // Nobody dies, so no hit is cut short by missing health.
        entities.SetComponent(target, new HealthState(100000, 100000));
        scene.Interaction.SetSelection([unit]);
        for (int i = 0; i < 20; i++) scene.Next();
        scene.Attack(unit, target);
        ShotForecast? before = null;
        for (int tick = 0; tick < 400; tick++)
        {
            ShotForecast? now = scene.Match.Services.Shots.Find(entities, unit, target);
            scene.Next();
            foreach (CombatEvent hit in scene.Match.Services.CombatRuntime.Events)
            {
                if (hit.Type != CombatEventType.DamageApplied || hit.Source != unit || hit.Target != target || hit.Tick != scene.Match.Simulation.CurrentTick) continue;
                ShotForecast forecast = Assert.NotNull(before ?? now);
                Assert.Equal(hit.Amount, forecast.Damage, 6);
                Assert.Equal(hit.ArmorResult?.Zone, forecast.Zone);
                if (yaw is 0 or 180 && forecast.Zone is { } zone) Assert.Equal(yaw == 0 ? ArmorZone.Front : ArmorZone.Rear, zone);
                Assert.Equal(trench, forecast.Protection < 1);
                return;
            }
            before = now;
        }
        Assert.Fail("Nobody fired.");
    }

    [Fact]
    public void AWeaponThatCannotHurtTheTargetGetsNoForecast()
    {
        using var scene = new FireStatusTests.Scene();
        EntityId unit = scene.Unit(UnitIds.RifleSquad, Blue, new(-15, 0, 50)), target = scene.Unit(UnitIds.MainBattleTank, Red, new(35, 0, 50));
        for (int i = 0; i < 20; i++) scene.Next();
        Assert.Null(scene.Match.Services.Shots.Find(scene.Match.Simulation.Entities, unit, target));
        // The own side is no target either.
        Assert.Null(scene.Match.Services.Shots.Find(scene.Match.Simulation.Entities, unit, unit));
    }

    private static UnitId Kind(int kind) => kind switch { 1 => UnitIds.MainBattleTank, 3 => UnitIds.InfantryFightingVehicle, _ => UnitIds.RifleSquad };

    [Fact]
    public void WhatAnUnseenEnemyDoesChangesNoMark()
    {
        using FireStatusTests.Scene quiet = new(), busy = new();
        var marks = new List<string>[2];
        for (int run = 0; run < 2; run++)
        {
            FireStatusTests.Scene scene = run == 0 ? quiet : busy;
            EntityRegistry entities = scene.Match.Simulation.Entities;
            EntityId unit = scene.Unit(UnitIds.MainBattleTank, Blue, new(-15, 0, 50)), target = scene.Unit(UnitIds.MainBattleTank, Red, new(35, 0, 50));
            entities.SetComponent(target, new HealthState(100000, 100000));
            scene.Interaction.SetSelection([unit]);
            for (int i = 0; i < 20; i++) scene.Next();
            scene.Attack(unit, target);
            PresentationSnapshot snapshot = scene.Next();
            for (int i = 0; i < 5; i++) snapshot = scene.Next();
            AimMark mark = Assert.Single(snapshot.Aim!.Marks);
            Assert.False(mark.Lost);
            Assert.Equal(target, mark.Entity);

            WorldTransform pose = entities.GetComponent<WorldTransform>(target);
            entities.SetComponent(target, pose with { Position = pose.Position + new Vector3(0, 0, 1400) });
            for (int i = 0; i < 12; i++) scene.Next();
            marks[run] = [];
            bool lost = false;
            for (int i = 0; i < 260; i++)
            {
                // Only one of both enemies moves on, is hurt and then dies, all of it out of sight.
                if (run == 1 && i == 20) entities.SetComponent(target, new HealthState(5, 100000));
                if (run == 1 && i == 30) entities.SetComponent(target, entities.GetComponent<WorldTransform>(target) with { Position = pose.Position + new Vector3(60, 0, 1500) });
                if (run == 1 && i == 60) entities.DestroyEntity(target);
                scene.Interaction.SetHover(target, scene.Match.Simulation.SessionId);
                snapshot = scene.Next();
                Assert.Null(snapshot.Aim!.Forecast);
                foreach (AimMark known in snapshot.Aim.Marks)
                {
                    Assert.True(known.Lost);
                    Assert.True(Vector3.Distance(pose.Position, known.Position) < 1);
                    lost = true;
                }
                marks[run].Add(string.Join(";", snapshot.Aim.Marks.Select(static known => known.Position.ToString())) + snapshot.Aim.Hits.Count);
            }
            Assert.True(lost);
            Assert.Empty(snapshot.Aim!.Marks);
        }
        Assert.Equal(marks[0], marks[1]);
    }

    [Fact]
    public void AVisibleKillGetsItsOwnMarkAndNoneForALostTarget()
    {
        using var scene = new FireStatusTests.Scene();
        EntityRegistry entities = scene.Match.Simulation.Entities;
        EntityId unit = scene.Unit(UnitIds.MainBattleTank, Blue, new(-15, 0, 50)), target = scene.Unit(UnitIds.MainBattleTank, Red, new(35, 0, 50));
        scene.Interaction.SetSelection([unit]);
        for (int i = 0; i < 20; i++) scene.Next();
        scene.Attack(unit, target);
        bool hit = false;
        for (int i = 0; i < 3000; i++)
        {
            PresentationSnapshot snapshot = scene.Next();
            hit |= snapshot.Aim!.Hits.Any(static mark => mark.Kind == HitMarkKind.Hit);
            if (entities.IsAlive(target)) { Assert.DoesNotContain(snapshot.Aim.Hits, static mark => mark.Kind == HitMarkKind.Kill); continue; }
            Assert.True(hit);
            for (int wait = 0; wait < 5 && !snapshot.Aim!.Hits.Any(static mark => mark.Kind == HitMarkKind.Kill); wait++) snapshot = scene.Next();
            Assert.Single(snapshot.Aim!.Hits, static mark => mark.Kind == HitMarkKind.Kill);
            Assert.Empty(snapshot.Aim.Marks);
            // The marks go away by themselves.
            for (int wait = 0; wait < 60; wait++) snapshot = scene.Next();
            Assert.Empty(snapshot.Aim!.Hits);
            return;
        }
        Assert.Fail("The enemy survived.");
    }

    [Fact]
    public void OwnUnitsThatAFireMissionCanHurtAreReportedBeforeIt()
    {
        using var scene = new FireStatusTests.Scene();
        EntityRegistry entities = scene.Match.Simulation.Entities;
        EntityId gun = scene.Unit(UnitIds.MobileArtillery, Blue, new(-60, 0, 60));
        ArtilleryWeaponDefinition weapon = scene.Match.Services.ArtilleryWeapons.GetRequired(entities.GetComponent<ArtilleryCapability>(gun).WeaponId);
        Vector3 at = entities.GetComponent<WorldTransform>(gun).Position;
        // The unit stands for all own units, also those that the player cannot see on the screen or that hide in a house.
        var target = at + new Vector3(weapon.MinimumRangeMeters + 120, 0, 0);
        var squads = new List<EntityId>();
        for (int i = 0; i < 12; i++)
        {
            EntityId squad = scene.Unit(UnitIds.RifleSquad, Blue, default);
            Vector3 place = target + new Vector3(0, 0, i * 6);
            scene.Match.Terrain.TrySampleHeight(place.X, place.Z, out float height);
            entities.SetComponent(squad, entities.GetComponent<WorldTransform>(squad) with { Position = place with { Y = height } });
            squads.Add(squad);
        }
        scene.Interaction.SetSelection([gun]);
        PresentationSnapshot snapshot = scene.Next();
        for (int i = 0; i < 10; i++) snapshot = scene.Next();
        FireMissionPlan plan = Assert.NotNull(FireMissionPlan.Create(snapshot, target, 3, smoke: false));
        Assert.Equal((1, 1, 3), (plan.Guns, plan.GunsInRange, plan.Rounds));
        Assert.Equal(weapon.DispersionRadiusMeters + weapon.AreaRadiusMeters, plan.DangerMeters);
        Assert.Equal(squads.Count(squad => Flat(entities, squad, target) <= plan.DangerMeters), plan.OwnInDanger);
        Assert.InRange(plan.OwnInDanger, 1, squads.Count);
        // Also where no gun reaches, and at the gun itself, so that nobody has to rely on the order being refused.
        FireMissionPlan near = Assert.NotNull(FireMissionPlan.Create(snapshot, at, 3, smoke: false));
        Assert.True(near is { GunsInRange: 0, TooClose: true, Rounds: 0, OwnInDanger: > 0 });
        Assert.True(FireMissionPlan.Create(snapshot, at + new Vector3(weapon.MaximumRangeMeters + 50, 0, 0), 3, smoke: false) is { GunsInRange: 0, TooClose: false });
        Assert.True(FireMissionPlan.Create(snapshot, target, 3, smoke: true) is null or { OwnInDanger: 0 });

        scene.Match.Simulation.SubmitCommand(new FireMissionCommand(Blue, [gun], target, 3, scene.Match.Simulation.CurrentTick), scene.Match.Simulation.CurrentTick.Next());
        var hurt = new HashSet<EntityId>();
        ulong launched = 0, flight = 0;
        for (int i = 0; i < 1500 && hurt.Count == 0 | i < 900; i++)
        {
            scene.Next();
            foreach (CombatEvent fact in scene.Match.Services.CombatRuntime.Events)
            {
                if (fact.Source != gun) continue;
                if (fact.Type == CombatEventType.ProjectileSpawned && launched == 0) launched = fact.Tick.Value;
                if (fact.Type == CombatEventType.Impact && flight == 0) flight = fact.Tick.Value - launched;
                if (fact.Type == CombatEventType.DamageApplied) hurt.Add(fact.Target);
            }
        }
        Assert.NotEmpty(hurt);
        Assert.All(hurt, squad => Assert.True(Flat(entities, squad, target) <= plan.DangerMeters));
        // The place of the burst varies a little with the spread.
        Assert.InRange(flight * scene.Match.Simulation.Clock.TickDuration.TotalSeconds, plan.FlightSeconds - 1, plan.FlightSeconds + 1);
    }

    private static float Flat(EntityRegistry entities, EntityId entity, Vector3 place) =>
        entities.IsAlive(entity) ? Vector2.Distance(new(entities.GetComponent<WorldTransform>(entity).Position.X, entities.GetComponent<WorldTransform>(entity).Position.Z), new(place.X, place.Z)) : 0;

    [Fact]
    public void TheReadoutNamesDistanceSideCoverLineOfFireAndEffect()
    {
        using var scene = new FireStatusTests.Scene();
        EntityId unit = scene.Unit(UnitIds.MainBattleTank, Blue, new(-15, 0, 50)), target = scene.Unit(UnitIds.InfantryFightingVehicle, Red, new(35, 0, 50));
        scene.Interaction.SetSelection([unit]);
        for (int i = 0; i < 20; i++) scene.Next();
        scene.Interaction.SetHover(target, scene.Match.Simulation.SessionId);
        PresentationSnapshot snapshot = scene.Next();
        for (int i = 0; i < 20; i++) snapshot = scene.Next();
        var ready = new HoverTooltipView(snapshot.SessionId, target, default, default, true, 1920, 1080, 1);
        // Before the pointer has rested, and in a mode that picks something else, nothing covers the battlefield.
        Assert.False(AimReadout.Target(snapshot, ready with { Ready = false }, default).IsValid);
        Assert.False(AimReadout.Target(snapshot, ready, new(TacticalTargetingMode.Retreat, 1, 0, 0, 3)).IsValid);
        Assert.Equal(target, AimReadout.Target(snapshot, ready, default));
        // While picking a target the words come at once.
        Assert.Equal(target, AimReadout.Target(snapshot, default, new TacticalTargetingView(TacticalTargetingMode.Attack, 1, 1, 1, 3) with { AttackTarget = target }));
        foreach ((string language, string distance, string line) in (ReadOnlySpan<(string, string, string)>)[("en", "Distance", "Clear"), ("de", "Entfernung", "Frei")])
            In(language, () =>
            {
                AimReadout readout = AimReadout.OfTarget(snapshot, target)!;
                Assert.Equal(5, readout.Lines.Count);
                Assert.Equal((distance, "50 m"), (readout.Lines[0].Caption, readout.Lines[0].Value));
                Assert.Equal(line, readout.Lines[3].Value);
                Assert.Equal((int)snapshot.Aim!.Forecast!.Effect + 1, readout.Effect);
                Assert.All(readout.Lines, static entry => Assert.DoesNotContain("Aim.", entry.Caption + entry.Value, StringComparison.Ordinal));
            });
    }

    [Fact]
    public void ShareDecidesTheThreeLevels()
    {
        Assert.Equal(AimEffect.Full, new AimForecast(default, 1, null, .7, 1).Effect);
        Assert.Equal(AimEffect.Reduced, new AimForecast(default, 1, null, .3, 1).Effect);
        Assert.Equal(AimEffect.Little, new AimForecast(default, 1, null, .29, 1).Effect);
    }

    [Fact]
    public void GridSquaresHaveOneLetterAndCoverTheWholeMap()
    {
        var world = new AxisAlignedBounds(new(-2048, 0, -2048), new(2048, 50, 2048));
        Assert.Equal(200, MapGrid.SquareMeters(world));
        Assert.Equal("A1", Name(world, new(-2048, 0, -2048)));
        Assert.Equal("U21", Name(world, new(2048, 0, 2048)));
        Assert.Equal("B3", Name(world, new(-1801, 0, -1601)));
        Assert.Equal("", Name(world, new(3000, 0, 0)));
        Assert.Equal(100, MapGrid.SquareMeters(new(Vector3.Zero, new(2000, 1, 900))));

        static string Name(AxisAlignedBounds world, Vector3 place) { Span<char> text = stackalloc char[8]; return text[..MapGrid.Square(text, world, place)].ToString(); }
    }

    [Fact]
    public void RangeRingsShowBothEndsAndEveryMarkHasItsOwnShape()
    {
        using var scene = new FireStatusTests.Scene();
        EntityId gun = scene.Unit(UnitIds.MobileArtillery, Blue, new(-60, 0, 60));
        scene.Interaction.SetSelection([gun]);
        PresentationSnapshot snapshot = scene.Next();
        AimRange range = snapshot.Aim!.Ranges[0];
        Assert.True(range.MinimumMeters > 0);
        var draw = new DebugDraw { Enabled = true };
        TargetMarks.DrawRanges(draw, scene.Match.Terrain, snapshot, 3);
        Assert.Equal(2, draw.Labels.Count);
        Assert.InRange(draw.Lines.Length, 2 * 72, 1000);

        var lines = new HashSet<int>();
        var camera = new RtsCamera();
        foreach (HitMarkKind kind in Enum.GetValues<HitMarkKind>())
        {
            draw.Clear();
            TargetMarks.DrawHits(draw, camera, [new(range.Position, kind, snapshot.Tick)], snapshot.Tick, 3);
            Assert.True(lines.Add(draw.Lines.Length), kind.ToString());
        }
    }

    private static void In(string language, Action body)
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        try { body(); }
        finally { CultureInfo.CurrentUICulture = before; }
    }
}
