using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class WeaponArcTests
{
    [Fact]
    public void ASelectedCrewShowsItsArcWhileItSetsUpAndWhenItIsReady()
    {
        PlayerId player = new(1), other = new(2);
        using MatchRuntime scenario = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, seed: 9821) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(westComputerControlled: false, eastComputerControlled: false) }, TestContext.Current.CancellationToken);
        EntityRegistry entities = scenario.Simulation.Entities;
        Vector3 place = entities.GetComponent<WorldTransform>(scenario.GetBase(player).StartingUnits[0]).Position + new Vector3(0, 0, 14);
        UnitDefinition definition = scenario.Services.UnitDefinitions[UnitIds.MachineGunTeam];
        EntityId team = scenario.UnitFactory.Create(definition, place, player), foreign = scenario.UnitFactory.Create(definition, place + new Vector3(12, 0, 0), other);
        var interaction = new PresentationInteractionState();
        var buffer = new PresentationSnapshotBuffer();
        scenario.Simulation.RegisterTickObserver(new PresentationExtractor(buffer, new PresentationExtractionContext(scenario, player, interaction,
            new PlayerCommandGateway(scenario.Simulation, scenario.Services.BuildingCommands, scenario.BattlefieldRuntime.MatchStateEntity))));
        interaction.SetSelection([foreign, team]);
        WeaponArc Arc(int ticks)
        {
            scenario.Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot current));
            return Assert.Single(current.SelectedSight!.WeaponArcs);
        }

        WeaponArc begun = Arc(1), half = Arc(30), ready = Arc(31);
        Assert.Equal((team, 90f, 220f), (begun.Unit, begun.Degrees, begun.RangeMeters));
        Assert.InRange(begun.Ready, 0, .05f);
        Assert.InRange(half.Ready, .4f, .6f);
        Assert.Equal(1, ready.Ready);
        Assert.Equal(entities.GetComponent<WeaponSetupState>(team).Direction, ready.Direction);

        // The short bow at the crew grows while the crew works. Nothing is drawn for a weapon that is carried.
        Assert.True(Points(begun).Length > 0);
        Vector3 origin = ready.Position;
        Assert.All(Points(ready), point => Assert.InRange(Angle(point - origin, ready.Direction), 0, 45.5f));
        Assert.InRange(ProgressEnd(half), -.5f, .5f);
        Assert.InRange(ProgressEnd(ready), 4, 4.5f);
        scenario.Simulation.SubmitCommand(new MoveEntitiesCommand(player, [team], place + new Vector3(0, 0, 40), scenario.Simulation.CurrentTick), scenario.Simulation.CurrentTick.Next());
        scenario.Simulation.RunTicks(15, TestContext.Current.CancellationToken);
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot moving));
        Assert.Empty(moving.SelectedSight!.WeaponArcs);
    }

    private static Vector3[] Points(WeaponArc arc) => [.. Lines(arc).SelectMany(static line => new[] { line.Start, line.End })];

    /// <summary>How far the short bow, which is the only opaque one, has come across the direction of the weapon.</summary>
    private static float ProgressEnd(WeaponArc arc) => Lines(arc).Where(static line => line.Color.W == 1).Max(line => Side(line.End - arc.Position, arc.Direction));

    private static DebugLine[] Lines(WeaponArc arc)
    {
        var draw = new DebugDraw { Enabled = true };
        WeaponArc.Draw(draw, [arc], null);
        return draw.Lines.ToArray();
    }

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Z);
    private static float Side(Vector3 way, Vector3 ahead) => way.X * ahead.Z - way.Z * ahead.X;
    private static float Angle(Vector3 way, Vector3 ahead) =>
        MathF.Acos(Math.Clamp(Vector2.Dot(Vector2.Normalize(Flat(way)), Flat(ahead)), -1, 1)) * 180 / MathF.PI;
}
