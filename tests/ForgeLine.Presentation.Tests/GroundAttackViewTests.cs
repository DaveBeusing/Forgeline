using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Presentation.Vehicles;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class GroundAttackViewTests
{
    private const int Bombs = 65, Rockets = 67;
    private const double Tick = .05;
    private static readonly AircraftTraits Jet = AircraftTraits.TryGet(UnitIds.GroundAttackAircraft, out AircraftTraits traits) ? traits : default;

    [Fact]
    public void TheRingChoosesTheNextLoad()
    {
        using var scene = new AirLiftViewTests.Scene();
        EntityId unit = scene.Unit(UnitIds.GroundAttackAircraft, new(0, 0, 30)), tank = scene.Unit(UnitIds.MainBattleTank, new(0, 0, 60));
        scene.Interaction.SetSelection([tank]);
        for (int item = Bombs; item <= Rockets; item++) Assert.False(scene.Button(item).Enabled);
        scene.Interaction.SetSelection([unit, tank]);
        Assert.Equal([false, true, true], Enumerable.Range(Bombs, 3).Select(item => scene.Button(item).Enabled));
        scene.Send(PlayerActionRequest.SetAircraftLoad([unit, tank], AircraftLoad.Rockets));
        Assert.Equal([true, true, false], Enumerable.Range(Bombs, 3).Select(item => scene.Button(item).Enabled));
        Assert.Equal(AircraftLoad.Rockets, scene.Entities.GetComponent<AircraftPayload>(unit).Wanted);
    }

    [Fact]
    public void ItsStatusNamesTheLoadAndTheNextOne()
    {
        using var scene = new AirLiftViewTests.Scene();
        EntityId unit = scene.Unit(UnitIds.GroundAttackAircraft, new(0, 0, 30)), tank = scene.Unit(UnitIds.MainBattleTank, new(0, 0, 60));
        scene.Entities.SetComponent(unit, new AircraftPayload(AircraftLoad.Bombs, AircraftLoad.Bombs, 4, 300, 0, default, true));
        Assert.Equal("4 BOMBS / 300 ROUNDS", GroundAttackText.StatusOf(scene.Entities, unit));
        scene.Entities.SetComponent(unit, new AircraftPayload(AircraftLoad.Rockets, AircraftLoad.Clusters, 6, 120, 0, default, true));
        Assert.Equal("6 ROCKETS / 120 ROUNDS / SMALL BOMBS NEXT", GroundAttackText.StatusOf(scene.Entities, unit));
        Assert.Empty(GroundAttackText.StatusOf(scene.Entities, tank));
    }

    [Fact]
    public void TheWheelsGoInAfterTheStartAndOutForTheLanding()
    {
        AircraftBody ground = Fly(null, 20, static _ => default, airborne: false);
        Assert.Equal(0, ground.GearIn);
        AircraftBody away = Fly(ground, 60, static _ => new(0, 6, 60));
        Assert.Equal(1, away.GearIn);
        Assert.Equal(1, Fly(null, 1, static _ => new(0, 0, 80)).GearIn);
        Assert.Equal(0, Fly(away, 60, static _ => new(0, -4, 45), landing: true).GearIn);
    }

    [Theory, InlineData(1), InlineData(-1)]
    public void ItBanksIntoATurnAndPointsWhereItClimbs(int side)
    {
        AircraftBody? body = null;
        for (int i = 0; i < 120; i++)
        {
            // 80 m/s with 0.3 rad/s are 24 m/s² to the inner side.
            float yaw = (float)(side * .3 * i * Tick);
            body = AircraftBody.Advance(body, Jet, Step(i, new(80 * MathF.Sin(yaw), 0, 80 * MathF.Cos(yaw))) with { Yaw = yaw });
        }

        Assert.InRange(-side * body!.Roll, .5f, Jet.Most * 1.1f);
        Assert.Equal((0, Vector3.Zero), (body.Yaw, body.Drift));
        Assert.True(Fly(null, 60, static _ => new(0, 25, 75)).Pitch < -.25f);
        Assert.True(Fly(null, 60, static _ => new(0, -25, 75)).Pitch > .2f);
    }

    [Fact]
    public void ShotDownItRollsOverAndDropsItsNose()
    {
        AircraftBody body = Fly(Fly(null, 20, static _ => new(0, 0, 80)), 60, static _ => new(0, -20, 70), condition: AircraftCondition.Falling);
        Assert.True(MathF.Abs(body.Roll) > 1.2f);
        Assert.True(body.Pitch > .3f);
        Assert.Equal(0, body.Yaw);
    }

    [Fact]
    public void WhatHasLeftIsGoneFromBelowTheWings()
    {
        foreach (AircraftLoad load in Enum.GetValues<AircraftLoad>())
            for (int left = 0; left <= 4; left++)
            {
                int stores = AircraftStores.Of(new(load, load, left, 300, 0, default, true));
                foreach (AircraftLoad other in Enum.GetValues<AircraftLoad>())
                    Assert.Equal(other == load ? left : 0, Enumerable.Range(1, 4).Count(place => AircraftStores.Shows(stores, (int)other * 5 + place)));
            }

        // More pieces than places look like a full rack.
        Assert.Equal(AircraftStores.Of(new(AircraftLoad.Rockets, AircraftLoad.Rockets, 8, 300, 0, default, true)), AircraftStores.Of(new(AircraftLoad.Rockets, AircraftLoad.Rockets, 4, 300, 0, default, true)));
    }

    [Fact]
    public void BombsFallWithoutAFlashAndBurstLikeShells()
    {
        foreach (WeaponId bomb in new[] { DirectorateContent.WeaponIds.Bomb, DirectorateContent.WeaponIds.SmallBomb })
        {
            Assert.True(GroundAttackText.IsBomb(bomb));
            Assert.False(VfxPresentationCatalog.IsMissile(bomb));
        }

        Assert.True(VfxPresentationCatalog.IsMissile(DirectorateContent.WeaponIds.AircraftRocket));
        Assert.True(GroundAttackText.IsLoad(DirectorateContent.WeaponIds.AircraftRocket));
        Assert.False(GroundAttackText.IsLoad(DirectorateContent.WeaponIds.AircraftCannon));
    }

    [Theory]
    [InlineData(VisualReferenceSceneKind.GroundAttackBombs)]
    [InlineData(VisualReferenceSceneKind.GroundAttackRockets)]
    [InlineData(VisualReferenceSceneKind.GroundAttackWreck)]
    [InlineData(VisualReferenceSceneKind.FlightPlan)]
    public void ScenesShowTheAircraftOfAMatch(VisualReferenceSceneKind kind)
    {
        VisualReferenceScene scene = VisualReferenceScene.Create(kind, CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create()));
        RenderInstance[] instances = scene.Snapshot.Instances.ToArray();
        TestContext.Current.TestOutputHelper!.WriteLine(string.Join(' ', instances.Where(static item => item.UnitFeature.Unit == UnitIds.GroundAttackAircraft).Select(static item => item.Transform.Position)) + " target " + scene.Target);
        Assert.Equal(kind == VisualReferenceSceneKind.FlightPlan ? 3 : 2, instances.Count(static item => item.UnitFeature.Unit == UnitIds.GroundAttackAircraft));
    }

    [Fact]
    public void EveryTextAboutLoadsHasWordsInBothLanguages()
    {
        var before = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            foreach (string culture in (string[])["en", "de"])
            {
                System.Globalization.CultureInfo.CurrentUICulture = new(culture);
                string[] items = ["LOAD BOMBS", "LOAD SMALL BOMBS", "LOAD ROCKETS"];
                foreach (string label in items.Concat(items.Select(static item => "Ring." + item)).Concat(["BOMBS", "SMALL BOMBS", "BOMBS NEXT", "SMALL BOMBS NEXT", "ROCKETS NEXT", "STRKFTR"]))
                    Assert.NotEqual(label, HudText.Get(label));
            }
        }
        finally { System.Globalization.CultureInfo.CurrentUICulture = before; }
    }

    private static AircraftBody Fly(AircraftBody? body, int ticks, Func<double, Vector3> velocity, bool airborne = true, bool landing = false, AircraftCondition condition = AircraftCondition.Sound)
    {
        for (int i = 1; i <= ticks; i++) body = AircraftBody.Advance(body, Jet, Step(i, velocity(i * Tick)) with { IsAirborne = airborne, IsLanding = landing, Condition = condition });
        return body!;
    }

    private static AircraftMotionStep Step(int tick, Vector3 velocity) => new(default, velocity, 0, tick * Tick, Tick, 7, AircraftCondition.Sound, true, true);
}
