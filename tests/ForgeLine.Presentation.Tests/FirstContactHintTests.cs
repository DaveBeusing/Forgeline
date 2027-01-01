using System.Globalization;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class FirstContactHintTests
{
    private static readonly PlayerId Red = new(2);

    [Fact]
    public void AHintComesOnceForASeenKindOfEnemyAndNeverForAHiddenOne()
    {
        using var match = WorldHoverExtractionTests.CreateScenario();
        var buffer = WorldHoverExtractionTests.Observe(match, new PresentationInteractionState());
        var guide = new EarlyGameGuidanceController();
        Vector3 home = match.Simulation.Entities.GetComponent<WorldTransform>(match.GetBase(new(1)).CommandCore).Position, theirs = match.Simulation.Entities.GetComponent<WorldTransform>(match.GetBase(Red).CommandCore).Position;
        // Far away behind the front: nobody sees it, so nothing may tell about it.
        Place(UnitIds.Gunship, theirs);
        EarlyGameGuidanceView view = Run(20);
        Assert.Equal("starting-base", view.ContentKey);

        EntityId tank = Place(UnitIds.MainBattleTank, home + new Vector3(60, 0, 0));
        view = Run(20);
        Assert.Equal("contact:Tank", view.ContentKey);
        Assert.Equal((1, "Contact.Title.Tank"), (view.SectionCount, view.Objective));
        // The next kind waits until the first hint is closed.
        Place(UnitIds.ScoutVehicle, home + new Vector3(60, 0, 20));
        Assert.Equal("contact:Tank", Run(20).ContentKey);
        Close();
        Assert.Equal("contact:LightVehicle", Run(1).ContentKey);
        Close();
        Assert.Equal("starting-base", Run(1).ContentKey);
        // The same kind does not come again.
        match.Simulation.Entities.DestroyEntity(tank);
        Place(UnitIds.AssaultTank, home + new Vector3(60, 0, 0));
        Assert.Equal("starting-base", Run(20).ContentKey);

        EntityId Place(UnitId unit, Vector3 place)
        {
            EntityId made = match.UnitFactory.Create(match.Services.UnitDefinitions[unit], match.Terrain.TrySampleHeight(place.X, place.Z, out float height) ? place with { Y = height } : place, Red);
            match.Simulation.Entities.SetComponent(made, new FirePolicyState(FirePolicy.HoldFire));
            return made;
        }

        EarlyGameGuidanceView Run(int ticks)
        {
            EarlyGameGuidanceView last = default;
            for (int tick = 0; tick < ticks; tick++)
            {
                match.Simulation.AdvanceOneTick();
                Assert.True(buffer.TryReadLatest(out var snapshot));
                last = guide.Update(snapshot, true);
            }

            return last;
        }

        void Close()
        {
            for (int page = 0; page < 20; page++) guide.Navigate(GuidanceNavigation.Read);
            guide.Navigate(GuidanceNavigation.PreviousSection);
        }
    }

    [Fact]
    public void HintsThatAreOffStayOffAndAForgottenOneLeaves()
    {
        using var match = WorldHoverExtractionTests.CreateScenario();
        var buffer = WorldHoverExtractionTests.Observe(match, new PresentationInteractionState());
        Vector3 home = match.Simulation.Entities.GetComponent<WorldTransform>(match.GetBase(new(1)).CommandCore).Position;
        EntityId tank = match.UnitFactory.Create(match.Services.UnitDefinitions[UnitIds.MainBattleTank], home + new Vector3(60, 0, 0), Red);
        match.Simulation.Entities.SetComponent(tank, new FirePolicyState(FirePolicy.HoldFire));
        match.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        Assert.True(buffer.TryReadLatest(out var snapshot));
        var off = new EarlyGameGuidanceController();
        Assert.Equal("starting-base", off.Update(snapshot, true, hints: false).ContentKey);
        Assert.Equal("starting-base", off.Update(snapshot, true).ContentKey);

        var hints = new FirstContactHints();
        hints.Observe(snapshot, true);
        Assert.Equal(UnitGroup.Tank, hints.Current);
        match.Simulation.RunTicks(FirstContactHints.ShownSeconds * FixedTickClock.DefaultTicksPerSecond, TestContext.Current.CancellationToken);
        Assert.True(buffer.TryReadLatest(out var later));
        hints.Observe(later, true);
        Assert.NotEqual(UnitGroup.Tank, hints.Current);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void EveryKindHasItsOwnHint(string language)
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            string[] texts = [.. Enum.GetValues<UnitGroup>().SelectMany(static group => new[] { "Contact." + group, "Contact.Title." + group }).Append("Contact.Once").Select(HudText.Get)];
            Assert.All(texts, static text => Assert.DoesNotContain("Contact.", text, StringComparison.Ordinal));
            Assert.Equal(texts.Length, texts.Distinct().Count());
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }
}
