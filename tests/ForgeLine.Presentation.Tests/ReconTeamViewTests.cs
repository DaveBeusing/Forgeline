using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Intelligence;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class ReconTeamViewTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void OnlyTheOwnSideSeesTheSectorAndTheMark()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = entities.GetComponent<WorldTransform>(match.GetBase(Blue).StartingUnits[0]).Position;
        EntityId team = Unit(UnitIds.ReconTeam, new(0, 0, 40), Blue), enemy = Unit(UnitIds.CargoTruck, new(0, 0, 100), Red);
        EntityId mortar = Unit(UnitIds.MortarTeam, new(10, 0, 30), Blue);
        var interaction = new PresentationInteractionState();
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction), other = WorldHoverExtractionTests.Observe(match, new(), Red);
        interaction.SetSelection([team]);

        PresentationSnapshot begun = Run(30), ready = Run(80);
        WeaponArc waiting = Assert.Single(begun.SelectedSight!.WeaponArcs), arc = Assert.Single(ready.SelectedSight!.WeaponArcs);
        Assert.InRange(waiting.Ready, .3f, .6f);
        Assert.Equal((team, 120f, 360f, 1f), (arc.Unit, arc.Degrees, arc.RangeMeters, arc.Ready));

        TargetMarkView mark = Assert.Single(ready.Marks.Targets);
        Assert.Equal(enemy, mark.Target);
        var bounds = match.Terrain.WorldBounds;
        Assert.Equal(enemy, Assert.Single(RtsMinimapModelBuilder.Build(ready, bounds, Blue).Symbols, static symbol => symbol.IsMarked).Entity);
        var draw = new DebugDraw { Enabled = true };
        ready.Marks.Draw(draw);
        Assert.Equal(32, draw.Lines.Length);

        // The circle at the pointer follows the same rule as the shells.
        interaction.SetSelection([mortar]);
        PresentationSnapshot aiming = Run(1);
        Vector3 marked = Assert.Single(aiming.Marks.Targets).Position;
        Assert.Equal(3, FireMissionOverlay.ScatterMeters(aiming, marked));
        Assert.Equal(6, FireMissionOverlay.ScatterMeters(aiming, marked - new Vector3(0, 0, 45)));

        Assert.True(other.TryReadLatest(out PresentationSnapshot theirs));
        Assert.Empty(theirs.Marks.Targets);
        Assert.DoesNotContain(RtsMinimapModelBuilder.Build(theirs, bounds, Red).Symbols, static symbol => symbol.IsMarked);

        PresentationSnapshot Run(ulong ticks)
        {
            match.Simulation.RunTicks(ticks, TestContext.Current.CancellationToken);
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            return snapshot;
        }

        EntityId Unit(UnitId kind, Vector3 offset, PlayerId side)
        {
            Vector3 place = home + offset;
            Assert.True(match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
            return match.UnitFactory.Create(match.Services.UnitDefinitions[kind], place, side);
        }
    }

    [Fact]
    public void AHiddenTeamAppearsInNoViewOfTheEnemy()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = entities.GetComponent<WorldTransform>(match.GetBase(Red).StartingUnits[0]).Position;
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, new(), Red);
        EntityId squad = Unit(UnitIds.RifleSquad, default, Red);
        // The nearest place at which nobody but the squad could see the team.
        EntityId team = default;
        PresentationSnapshot? hidden = null;
        for (int degrees = 0; degrees < 360 && hidden is null; degrees += 30)
        {
            float angle = degrees * MathF.PI / 180;
            if (team.IsValid) entities.DestroyEntity(team);
            team = Unit(UnitIds.ReconTeam, new Vector3(MathF.Sin(angle), 0, MathF.Cos(angle)) * 95, Blue);
            match.Simulation.RunTicks((uint)Concealment.QuietTicks + 10, TestContext.Current.CancellationToken);
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot current));
            if (!match.Intelligence.IsEntityCurrentlyDetected(new((uint)Red.Value), team)) hidden = current;
        }

        Assert.NotNull(hidden);
        Assert.True(entities.IsAlive(squad));
        Assert.DoesNotContain(Enumerable.Range(0, hidden.InstanceCount), index => hidden.GetCore(index).Entity == team);
        Assert.DoesNotContain(RtsMinimapModelBuilder.Build(hidden, match.Terrain.WorldBounds, Red).Symbols, symbol => symbol.Entity == team);

        EntityId Unit(UnitId kind, Vector3 offset, PlayerId side)
        {
            Vector3 place = home + offset;
            Assert.True(match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
            return match.UnitFactory.Create(match.Services.UnitDefinitions[kind], place, side);
        }
    }
}
