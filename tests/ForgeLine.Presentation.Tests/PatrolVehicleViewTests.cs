using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class PatrolVehicleViewTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void ShotsOfPassengersComeFromTheVehicle()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = entities.GetComponent<WorldTransform>(match.GetBase(Blue).StartingUnits[0]).Position;
        EntityId vehicle = Unit(UnitIds.PatrolVehicle, new(0, 0, 40), Blue), squad = Unit(UnitIds.RifleSquad, new(0, 0, 28), Blue);
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, new());
        match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [squad, vehicle], home, match.Simulation.CurrentTick, shape: new() { Transport = TransportOrder.Board }), match.Simulation.CurrentTick.Next());
        for (int tick = 0; tick < 400 && !entities.HasComponent<Passenger>(squad); tick++) match.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
        Assert.True(entities.HasComponent<Passenger>(squad));
        entities.SetComponent(Unit(UnitIds.CargoTruck, new(0, 0, 100), Red), new HealthState(9000, 9000));
        // Only the squad may fire.
        entities.RemoveComponent<AutoTargetState>(vehicle);
        entities.AddComponent(vehicle, new AutoTargetState(false));
        VfxEffectKind[] wanted = [VfxEffectKind.MuzzleInfantry, VfxEffectKind.ProjectileBulletTracer];
        var seen = new HashSet<VfxEffectKind>();
        for (int tick = 0; tick < 200 && seen.Count < wanted.Length; tick++)
        {
            match.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            foreach (RenderInstance instance in snapshot.Instances.ToArray())
            {
                Assert.NotEqual(squad, instance.Entity);
                if (!instance.VfxFeature.IsSpecified || !wanted.Contains(instance.VfxFeature.Kind)) continue;
                if (instance.VfxFeature.Kind == VfxEffectKind.MuzzleInfantry)
                    Assert.InRange(Vector3.Distance(instance.Transform.Position, entities.GetComponent<WorldTransform>(vehicle).Position), .5f, 3);
                seen.Add(instance.VfxFeature.Kind);
            }
        }
        Assert.Equal(wanted.Length, seen.Count);

        EntityId Unit(UnitId kind, Vector3 offset, PlayerId side)
        {
            Vector3 place = home + offset;
            Assert.True(match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
            return match.UnitFactory.Create(match.Services.UnitDefinitions[kind], place, side);
        }
    }
}
