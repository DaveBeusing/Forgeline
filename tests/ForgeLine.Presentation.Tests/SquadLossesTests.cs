using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Presentation.Squads;
using Xunit;

namespace ForgeLine.Presentation.Tests;

/// <summary>The soldiers of a squad in a real match: losses, picking and what the rest of the interface sees.</summary>
public sealed class SquadLossesTests
{
    [Fact]
    public void LostSoldiersFallWhereTheyStoodAndAreNoUnits()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        EntityId squad = match.GetBase(new PlayerId(1)).StartingUnits.First(entities.HasComponent<SuppressionProfile>);
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, new PresentationInteractionState());
        PresentationSnapshot Next()
        {
            match.Simulation.AdvanceOneTick();
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            return snapshot;
        }
        static SquadSoldiers SoldiersOf(PresentationSnapshot snapshot, EntityId entity) =>
            snapshot.Instances.ToArray().Single(instance => instance.Entity == entity).MechanicalPose.Infantry.Soldiers!;
        static RenderInstance[] Fallen(PresentationSnapshot snapshot) =>
            [.. snapshot.Instances.ToArray().Where(static instance => instance.MechanicalPose.Infantry is { IsSpecified: true, Action: InfantryAction.Death })];

        double maximum = entities.GetComponent<HealthState>(squad).Maximum;
        void SetHealth(double share) => entities.SetComponent(squad, new HealthState(maximum * share, maximum));
        PresentationSnapshot before = Next(); before = Next();
        Assert.Equal(4, SoldiersOf(before, squad).All.ToArray().Count(static soldier => soldier.IsPresent));
        Assert.Empty(Fallen(before));

        SetHealth(.5);
        PresentationSnapshot after = Next();
        Assert.Equal(2, SoldiersOf(after, squad).All.ToArray().Count(static soldier => soldier.IsPresent));
        RenderInstance[] fallen = Fallen(after);
        Assert.Equal(2, fallen.Length);
        RenderInstance standing = before.Instances.ToArray().Single(instance => instance.Entity == squad);
        foreach (RenderInstance one in fallen)
        {
            int soldier = Enumerable.Range(0, 4).Single(i => one.MechanicalPose.Infantry.Soldiers![i].IsPresent);
            Assert.False(SoldiersOf(after, squad)[soldier].IsPresent);
            Assert.True(SquadSoldiers.TryLocate(standing, soldier, out Vector3 stood) && SquadSoldiers.TryLocate(one, soldier, out Vector3 lies) && Vector3.Distance(stood, lies) < .01f);
            Assert.False(one.Selectable.IsSelectable);
            Assert.False(one.UnitFeature.IsWreck);
        }
        // They stay for a while and never come back.
        int seconds = (int)(FallenSoldiers.Seconds * 20);
        for (int tick = 0; tick < seconds - 60; tick++) after = Next();
        Assert.Equal(2, Fallen(after).Length);
        Assert.All(Fallen(after), static one => Assert.All(one.MechanicalPose.Infantry.Soldiers!.All.ToArray(), static soldier => Assert.Equal(0, soldier.Sunk)));
        for (int tick = 0; tick < 100; tick++) after = Next();
        Assert.Empty(Fallen(after));

        SetHealth(1);
        Assert.Equal(4, SoldiersOf(Next(), squad).All.ToArray().Count(static soldier => soldier.IsPresent));
    }

    [Fact]
    public void TheReferenceSceneShowsEveryFormation()
    {
        VisualReferenceScene scene = VisualReferenceScene.Create(VisualReferenceSceneKind.SquadFormations, CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create()));
        RenderInstance[] squads = [.. scene.Snapshot.Instances.ToArray().Where(instance => instance.MechanicalPose.Infantry.Soldiers is not null &&
            Vector3.Distance(instance.Transform.Position, scene.Target) < 45)];
        Assert.Equal(2, squads.Count(static squad => squad.MechanicalPose.Infantry.Action == InfantryAction.Death));
        int[] standing = [.. squads.Where(static squad => squad.MechanicalPose.Infantry.Action != InfantryAction.Death)
            .Select(static squad => squad.MechanicalPose.Infantry.Soldiers!.All.ToArray().Count(static soldier => soldier.IsPresent)).Order()];
        Assert.Equal([2, 4, 4, 4, 4], standing);
        Soldier[] marching = Assert.Single(squads.Select(static squad => squad.MechanicalPose.Infantry.Soldiers!.All.ToArray()),
            static soldiers => soldiers.All(static soldier => soldier.Pose.Action is InfantryAction.Walk or InfantryAction.Run));
        // They follow the street one behind the other, and go around what stands in the way.
        Assert.True(marching.Max(static soldier => soldier.Place.Y) - marching.Min(static soldier => soldier.Place.Y) > 4, string.Join(" ", marching.Select(static soldier => soldier.Place)));
        Assert.All(marching, static soldier => Assert.InRange(MathF.Abs(soldier.Place.X), 0, 2));
    }

    [Fact]
    public void ASquadSeenForTheFirstTimeShowsItsStrengthWithoutLosses()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        EntityId squad = match.GetBase(new PlayerId(1)).StartingUnits.First(entities.HasComponent<SuppressionProfile>);
        double maximum = entities.GetComponent<HealthState>(squad).Maximum;
        entities.SetComponent(squad, new HealthState(maximum * .3, maximum));
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, new PresentationInteractionState());
        match.Simulation.AdvanceOneTick(); match.Simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
        RenderInstance[] posed = [.. snapshot.Instances.ToArray().Where(static instance => instance.MechanicalPose.Infantry.Action == InfantryAction.Death)];
        Assert.Empty(posed);
        Assert.Equal(2, snapshot.Instances.ToArray().Single(instance => instance.Entity == squad).MechanicalPose.Infantry.Soldiers!.All.ToArray().Count(static soldier => soldier.IsPresent));
    }

    [Fact]
    public void EverySoldierCanBeClickedAndBoxed()
    {
        Soldier At(float x, float z, bool present = true) => new(present, new(x, z), 0, 0, new(true, InfantryAction.Idle, 0, true), default);
        var soldiers = new SquadSoldiers([At(0, 3), At(3, 0), At(-3, 0), At(0, -3, present: false)]);
        var squad = new RenderInstance(new(5, 1), new(new(0, .9f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, .4f), new(1.8f)), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World,
            Selectable: new(new PlayerId(1), ControllableEntityCategory.Unit, true), UnitFeature: new(UnitIds.RifleSquad, UnitPresentationDamageState.Intact),
            MechanicalPose: new MechanicalPose(true, 0, 0, 0, -1, 0, 0) { Infantry = new InfantryAnimationPose(true, InfantryAction.Idle, 0, true) with { Soldiers = soldiers } });
        var buffer = new PresentationSnapshotBuffer(); buffer.Publish(new PresentationSnapshot(new(1), TimeSpan.FromMilliseconds(50), 1, [squad]));
        var world = new RenderWorld(); world.Update(buffer);
        RtsCamera camera = SameTypeSelectionTests.Camera();
        var filter = new SelectionFilter(new PlayerId(1), ControllableEntityCategory.Unit);
        for (int i = 0; i < 4; i++)
        {
            bool present = SquadSoldiers.TryLocate(squad, i, out Vector3 feet);
            Assert.Equal(i != 3, present);
            Vector2 point = camera.WorldToScreen(feet + new Vector3(0, .9f, 0), 1600, 900).Position;
            Assert.Equal(present, SelectionPicking.TryPick(camera, world, filter, point, 1600, 900, 1, out EntityId hit));
            if (present) Assert.Equal(squad.Entity, hit);
            Assert.Equal(present ? 1 : 0, SelectionPicking.PickBox(camera, world, filter, point - new Vector2(3), point + new Vector2(3), 1600, 900, 1).Length);
        }
    }
}
