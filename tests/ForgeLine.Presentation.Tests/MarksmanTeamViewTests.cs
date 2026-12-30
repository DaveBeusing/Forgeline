using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class MarksmanTeamViewTests
{
    private const int CrewsFirst = 29, SpecialistsFirst = 30, NearestFirst = 31;
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void TheMenuChangesWhomTheTeamTakesFirst()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        Vector3 home = Home(match, Blue);
        EntityId team = Unit(match, UnitIds.MarksmanTeam, home + new Vector3(0, 0, 40), Blue), squad = Unit(match, UnitIds.RifleSquad, home + new Vector3(10, 0, 40), Blue);
        var interaction = new PresentationInteractionState();
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);

        interaction.SetSelection([squad]);
        Assert.Equal("NO MARKSMEN", State(CrewsFirst).DisabledReason);
        interaction.SetSelection([team, squad]);
        Assert.Equal("ALREADY SET", State(CrewsFirst).DisabledReason);
        Assert.True(State(SpecialistsFirst).CanActivate);
        Assert.Equal(1, Read().PlayerActions!.Tactical!.EligibleCount(NearestFirst));

        match.Simulation.SubmitCommand(PlayerTacticalActionCommand.SetTargetChoice(Blue, [team, squad], TargetChoice.Nearest, match.Simulation.CurrentTick,
            match.Intelligence, match.Services.Weapons, match.Services.ArtilleryWeapons), match.Simulation.CurrentTick.Next());
        match.Simulation.RunTicks(2, TestContext.Current.CancellationToken);
        Assert.True(State(CrewsFirst).CanActivate);
        Assert.Equal("ALREADY SET", State(NearestFirst).DisabledReason);

        PlayerActionDockItemState State(int item) => PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, item, Read().PlayerActions);

        PresentationSnapshot Read()
        {
            match.Simulation.AdvanceOneTick();
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            return snapshot;
        }
    }

    [Fact]
    public void AHeardShotIsARoughMarkThatFades()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        Vector3 home = Home(match, Red);
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, new(), Red);
        EntityId squad = Unit(match, UnitIds.RifleSquad, home, Red);
        FactionId red = new((uint)Red.Value);
        // A place that nobody sees.
        match.Simulation.RunTicks(2, TestContext.Current.CancellationToken);
        Vector3 place = Enumerable.Range(0, 12).Select(step => home + new Vector3(MathF.Sin(step * MathF.PI / 6), 0, MathF.Cos(step * MathF.PI / 6)) * 210)
            .First(spot => match.Terrain.TrySampleHeight(spot.X, spot.Z, out _) && match.Intelligence.GetTerrainState(red, match.Intelligence.WorldToCell(spot)) != IntelligenceState.Visible);
        EntityId team = Unit(match, UnitIds.MarksmanTeam, place, Blue);
        match.Simulation.Entities.AddComponent(team, new LoudShot(220, match.Simulation.Entities.GetComponent<WorldTransform>(team).Position, match.Simulation.CurrentTick));

        PresentationSnapshot heard = Run(3);
        Assert.True(match.Simulation.Entities.IsAlive(squad));
        IntelligenceContact contact = Assert.Single(heard.Intelligence!.Contacts, static contact => contact.IsHeard);
        Assert.False(contact.IsAir);
        Assert.Contains(RtsMinimapModelBuilder.Build(heard, match.Terrain.WorldBounds, Red).Symbols, symbol => symbol is { Kind: RtsMinimapSymbolKind.DetectedContact, IsAir: false } && symbol.WorldPosition == contact.LastKnownPosition);
        PresentationSnapshot later = Run(LoudShot.NoticedTicks + AirGroundMarks.FadeTicks + 5);
        Assert.DoesNotContain(RtsMinimapModelBuilder.Build(later, match.Terrain.WorldBounds, Red).Symbols, symbol => symbol.WorldPosition == contact.LastKnownPosition);

        PresentationSnapshot Run(int ticks)
        {
            match.Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            return snapshot;
        }
    }

    [Fact]
    public void TheArcOfTheWeaponShowsOnce()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityId team = Unit(match, UnitIds.MarksmanTeam, Home(match, Blue) + new Vector3(0, 0, 40), Blue);
        var interaction = new PresentationInteractionState();
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        interaction.SetSelection([team]);
        match.Simulation.RunTicks(50, TestContext.Current.CancellationToken);
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
        WeaponArc arc = Assert.Single(snapshot.SelectedSight!.WeaponArcs);
        Assert.Equal((90f, 320f, 1f), (arc.Degrees, arc.RangeMeters, arc.Ready));
    }

    [Fact]
    public void BulletsLookAndSoundLikeBullets()
    {
        WeaponCatalog weapons = DirectorateContent.CreateWeaponCatalog();
        Assert.All(DirectorateContent.CreateUnitCatalog().Definitions.Where(static unit => unit.HasDirectWeapon), unit =>
        {
            if (weapons.GetRequired(unit.WeaponId).DeliveryModel != WeaponDeliveryModel.Hitscan) return;
            Assert.True(VfxPresentationCatalog.ResolveProjectile(unit.WeaponId) is VfxEffectKind.ProjectileBulletTracer or VfxEffectKind.ProjectileMachineGunTracer, unit.Key);
        });
        Assert.Equal(VfxEffectKind.MuzzleInfantry, VfxPresentationCatalog.ResolveMuzzle(DirectorateContent.WeaponIds.MarksmanRifle));
        Assert.Equal(VfxEffectKind.MuzzleInfantry, VfxPresentationCatalog.ResolveMuzzle(DirectorateContent.WeaponIds.ReconCarbine));
    }

    private static Vector3 Home(MatchRuntime match, PlayerId side) => match.Simulation.Entities.GetComponent<WorldTransform>(match.GetBase(side).StartingUnits[0]).Position;

    private static EntityId Unit(MatchRuntime match, UnitId kind, Vector3 place, PlayerId side)
    {
        Assert.True(match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
        return match.UnitFactory.Create(match.Services.UnitDefinitions[kind], place, side);
    }
}
