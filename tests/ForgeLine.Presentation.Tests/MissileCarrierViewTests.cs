using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class MissileCarrierViewTests
{
    private static readonly PlayerId Blue = new(1);

    [Fact]
    public void ItsMissilesLookLikeThoseOfTheAntiTankTeam()
    {
        WeaponId vehicle = DirectorateContent.WeaponIds.VehicleMissile, team = DirectorateContent.WeaponIds.AntiTankMissile;
        Assert.Equal(VfxPresentationCatalog.ResolveMuzzle(team), VfxPresentationCatalog.ResolveMuzzle(vehicle));
        Assert.Equal(VfxPresentationCatalog.ResolveProjectile(team), VfxPresentationCatalog.ResolveProjectile(vehicle));
        Assert.Equal(VfxPresentationCatalog.ResolveImpactExplosion(team), VfxPresentationCatalog.ResolveImpactExplosion(vehicle));
    }

    [Fact]
    public void ThePlayerSeesEveryMissileAndCanChooseWhenTheVehicleLeaves()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 place = entities.GetComponent<WorldTransform>(match.GetBase(Blue).StartingUnits[0]).Position + new Vector3(0, 0, 40);
        Assert.True(match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
        EntityId vehicle = match.UnitFactory.Create(match.Services.UnitDefinitions[UnitIds.MissileCarrier], place, Blue);
        var interaction = new PresentationInteractionState();
        interaction.SetSelection([vehicle]);
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        PresentationSnapshot now = Advance(5);
        foreach (int item in (int[])[17, 18, 19])
        {
            Assert.True(PlayerActionDockHudModel.ResolveItemState(PlayerActionPanelMode.Tactical, item, now.PlayerActions!).CanActivate);
            Assert.Equal(1, now.PlayerActions!.Tactical!.EligibleCount(item));
        }
        Assert.Equal("MISSILES 4/4", MissileRackText.Of(Assert.Single(now.Racks.Vehicles)));

        entities.SetComponent(vehicle, entities.GetComponent<WeaponState>(vehicle) with { MagazineShotsRemaining = 1 });
        entities.SetComponent(vehicle, entities.GetComponent<MissileRack>(vehicle) with { Ready = 1 });
        now = Advance(1);
        // It has to stand first.
        for (int tick = 0; tick < 80 && !(now.Racks.Vehicles[0].Loaded > 0); tick++) now = Advance(1);
        now = Advance(120);
        MissileRackView view = Assert.Single(now.Racks.Vehicles);
        Assert.InRange(view.Loaded, .45f, .6f);
        Assert.StartsWith("MISSILES 1/4, LOADING ", MissileRackText.Of(view), StringComparison.Ordinal);
        RenderInstance picture = now.Instances.Single(instance => instance.Entity == vehicle);
        Assert.InRange(picture.MechanicalPose.Vehicle.Missiles, 1.45f, 1.6f);
        now = Advance(150);
        Assert.Equal(2, now.Racks.Vehicles[0].Ready);

        PresentationSnapshot Advance(int ticks)
        {
            match.Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot latest));
            return latest;
        }
    }
}
