using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Presentation.Vehicles;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class FighterViewTests
{
    [Theory]
    [InlineData(0, 0, AirspaceState.Own, AirspaceState.Open)]
    [InlineData(1, 0, AirspaceState.Open, AirspaceState.Own)]
    [InlineData(0, 1, AirspaceState.Own, AirspaceState.Enemy)]
    [InlineData(3, 2, AirspaceState.Open, AirspaceState.Contested)]
    [InlineData(3, 2, AirspaceState.Own, AirspaceState.Own)]
    [InlineData(2, 2, AirspaceState.Own, AirspaceState.Contested)]
    [InlineData(4, 2, AirspaceState.Contested, AirspaceState.Own)]
    [InlineData(2, 4, AirspaceState.Contested, AirspaceState.Enemy)]
    [InlineData(2, 3, AirspaceState.Enemy, AirspaceState.Enemy)]
    [InlineData(2, 3, AirspaceState.Contested, AirspaceState.Contested)]
    public void WhoHasClearlyMoreInTheAirControlsIt(int own, int enemy, AirspaceState before, AirspaceState expected) => Assert.Equal(expected, AirspaceRules.Classify(own, enemy, before));

    [Fact]
    public void EveryMissileThatHasLeftIsGoneFromTheWings()
    {
        for (int left = 0; left <= 6; left++)
        {
            int stores = AircraftStores.OfFighter(new AirFighter(default, default, default, default, left, 200, false, true));
            Assert.Equal(left, Enumerable.Range(101, 6).Count(part => AircraftStores.Shows(stores, part)));
            Assert.DoesNotContain(Enumerable.Range(1, 14), part => AircraftStores.Shows(stores, part));
        }

        Assert.DoesNotContain(Enumerable.Range(101, 6), part => AircraftStores.Shows(14, part));
    }

    [Fact]
    public void ItsStatusNamesTheManoeuvreAndWhatIsLeft()
    {
        using var scene = new AirLiftViewTests.Scene();
        EntityId unit = scene.Unit(UnitIds.Fighter, new(0, 0, 30)), tank = scene.Unit(UnitIds.MainBattleTank, new(0, 0, 60));
        foreach ((AirCombatStep step, string text) in new[] { (AirCombatStep.Free, ""), (AirCombatStep.Approach, "CLOSES IN"), (AirCombatStep.Extend, "GAINS DISTANCE"), (AirCombatStep.Gun, "FIRES THE GUN"), (AirCombatStep.Evade, "EVADES A MISSILE") })
        {
            scene.Entities.SetComponent(unit, new AirFighter(step, default, default, default, 4, 120, false, true));
            Assert.Equal(text, FlightText.StatusOf(scene.Entities, unit, default));
        }

        Assert.Equal("4 MISSILES / 120 ROUNDS", FlightText.ArmsOf(scene.Entities, unit));
        Assert.Empty(FlightText.ArmsOf(scene.Entities, tank));
    }

    [Theory]
    [InlineData(VisualReferenceSceneKind.FighterMissile)]
    [InlineData(VisualReferenceSceneKind.FighterChase)]
    [InlineData(VisualReferenceSceneKind.FighterAirspace)]
    public void ScenesShowAFightOfAMatch(VisualReferenceSceneKind kind)
    {
        VisualReferenceScene scene = VisualReferenceScene.Create(kind, CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create()));
        RenderInstance[] fighters = [.. scene.Snapshot.Instances.ToArray().Where(static item => item.UnitFeature.Unit == UnitIds.Fighter)];
        TestContext.Current.TestOutputHelper!.WriteLine(string.Join(' ', fighters.Select(static item => item.Transform.Position)) + " target " + scene.Target);
        Assert.InRange(fighters.Length, 2, 3);
        if (kind != VisualReferenceSceneKind.FighterAirspace) return;
        var sectors = scene.Snapshot.StrategicOverlay!.Sectors!.Sectors;
        TestContext.Current.TestOutputHelper!.WriteLine(string.Join(", ", sectors.Select(static sector => sector.Caption)));
        Assert.Contains(sectors, static sector => sector.Airspace == AirspaceState.Own);
        Assert.Contains(sectors, static sector => sector.Airspace == AirspaceState.Contested);
        Assert.Contains(sectors, static sector => sector.Airspace == AirspaceState.Enemy);
    }

    [Fact]
    public void EveryNewTextHasWordsInBothLanguages()
    {
        var before = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            foreach (string culture in (string[])["en", "de"])
            {
                System.Globalization.CultureInfo.CurrentUICulture = new(culture);
                foreach (string label in (string[])["CLOSES IN", "GAINS DISTANCE", "FIRES THE GUN", "EVADES A MISSILE", "INTERCEPTION", "OUR AIRSPACE", "AIRSPACE CONTESTED", "ENEMY AIRSPACE", "MISSILES", "ROUNDS", "FIGHTR"])
                    Assert.NotEqual(label, HudText.Get(label));
            }
        }
        finally { System.Globalization.CultureInfo.CurrentUICulture = before; }
    }
}
