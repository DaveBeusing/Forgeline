using System.Globalization;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class RankPresentationTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void SelectedOwnUnitsShowTheirRankAndEnemiesOnlyWhenTheyAreIdentified()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = entities.GetComponent<WorldTransform>(match.GetBase(Blue).StartingUnits[0]).Position;
        EntityId veteran = Unit(UnitIds.RifleSquad, Blue, new(0, 0, 40), 260), recruit = Unit(UnitIds.RifleSquad, Blue, new(0, 0, 60), 20);
        EntityId near = Unit(UnitIds.MainBattleTank, Red, new(0, 0, 80), 500), far = Unit(UnitIds.MainBattleTank, Red, new(0, 0, 1500), 500);
        entities.SetComponent(near, new FirePolicyState(FirePolicy.HoldFire, EntityId.Invalid));
        var interaction = new PresentationInteractionState();
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);

        PresentationSnapshot both = Look(EntityId.Invalid, veteran, recruit);
        RankView mark = Assert.Single(both.Ranks.Units);
        Assert.Equal((veteran, UnitRank.Veteran), (mark.Unit, mark.Rank));
        Assert.True(mark.Top.Y > entities.GetComponent<WorldTransform>(veteran).Position.Y);
        Assert.Null(both.PlayerExperience!.Value.Selection.Experience);
        Assert.Equal(UnitRank.Veteran, Look(EntityId.Invalid, veteran).PlayerExperience!.Value.Selection.Experience!.Value.Rank);
        Assert.Empty(Look(EntityId.Invalid, near).Ranks.Units);

        var faction = new FactionId(1);
        for (int tick = 0; tick < 40 && !match.Intelligence.IsEntityCurrentlyIdentified(faction, near); tick++) Look(EntityId.Invalid);
        Assert.Equal(UnitRank.Elite, Look(near).Hover!.Value.EnemyRank);
        Assert.False(match.Intelligence.IsEntityCurrentlyIdentified(faction, far));
        Assert.Null(Look(far).Hover);

        EntityId Unit(UnitId kind, PlayerId owner, Vector3 offset, double points)
        {
            Vector3 place = home + offset;
            Assert.True(match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
            EntityId unit = match.UnitFactory.Create(match.Services.UnitDefinitions[kind], place, owner);
            entities.SetComponent(unit, entities.GetComponent<UnitExperience>(unit) with { Points = points });
            return unit;
        }
        PresentationSnapshot Look(EntityId hover, params EntityId[] selection)
        {
            interaction.SetSelection(selection);
            interaction.SetHover(hover, match.Simulation.SessionId);
            match.Simulation.AdvanceOneTick();
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            return snapshot;
        }
    }

    [Theory]
    [InlineData("en", "RANK: VETERAN / DESTROYED 3 / DAMAGE 212 / 50% TO ELITE", "RELOAD -10% / RECOVERY +20% / SIGHT +10%", "ENEMY: RIFLE SQUAD / SEASONED / DESTROYED 1 / DAMAGE 90 / SURVIVED 40 / LOST")]
    [InlineData("de", "RANG: VETERAN / ZERSTOERT 3 / SCHADEN 212 / 50% BIS ELITE", "NACHLADEN -10% / ERHOLUNG +20% / SICHT +10%", "GEGNER: RIFLE SQUAD / ERFAHREN / ZERSTOERT 1 / SCHADEN 90 / UEBERSTANDEN 40 / VERLOREN")]
    public void TheTextsNameRankResultsAndBonuses(string culture, string results, string bonuses, string report)
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var experience = new UnitExperience(RankBonus.Default, 350, 212.4, 0, 3, 0, default);
            Assert.Equal(results, RankText.Results(experience));
            Assert.Equal(bonuses, RankText.Bonuses(experience));
            Assert.Equal(report, RankText.Report(new MatchDebriefUnit(false, "Rifle Squad", UnitRank.Seasoned, 130, 1, 90, 40, true)));
            foreach (UnitRank rank in Enum.GetValues<UnitRank>()) Assert.NotEqual(rank.ToString(), RankText.Name(rank));
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }
}
