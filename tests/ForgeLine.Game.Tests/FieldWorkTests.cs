using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class FieldWorkTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(1, 0, 3)]
    [InlineData(0, 1, 1)]
    [InlineData(2, 0, 6)]
    [InlineData(5, 0, 9)]
    public void APositionOnlyGrowsWhileSomebodyWorksOnIt(int engineers, int squads, int thirds)
    {
        using var field = new FortificationTests.Field();
        EntityId site = Site(field, BuildingIds.BarrierWall, field.Center);
        field.Run(40);
        Assert.Equal(0u, field.Entities.GetComponent<ConstructionSite>(site).ProgressTicks);
        for (int i = 0; i < engineers + squads; i++) field.Unit(i < engineers ? UnitIds.CombatEngineer : UnitIds.RifleSquad, field.Center + new Vector3(i * 3 - 6, 0, -4.5f), Blue);
        field.Run(30);
        uint before = field.Entities.GetComponent<ConstructionSite>(site).ProgressTicks;
        field.Run(30);
        Assert.Equal((uint)(10 * thirds), field.Entities.GetComponent<ConstructionSite>(site).ProgressTicks - before);
        Assert.Equal(Math.Min(FieldWork.MaximumCrew, engineers + squads), field.Entities.GetComponent<SiteCrew>(site).Workers);
        if (thirds == 0) return;
        field.Run(700);
        Assert.True(field.Entities.HasComponent<CompletedBuilding>(site));
        Assert.False(field.Entities.HasComponent<SiteCrew>(site));
        Assert.Equal(0, field.Entities.GetComponentCount<FieldWorkOrder>());
    }

    [Fact]
    public void AnInterruptedSiteKeepsItsProgressAndItsMaterial()
    {
        using var field = new FortificationTests.Field();
        EntityId engineer = field.Unit(UnitIds.CombatEngineer, field.Center + new Vector3(0, 0, -5), Blue);
        double steel = field.Steel;
        EntityId site = Site(field, BuildingIds.BarrierWall, field.Center);
        field.Run(80);
        uint progress = field.Entities.GetComponent<ConstructionSite>(site).ProgressTicks;
        Assert.InRange(progress, 30u, 80u);

        // The player needs the engineer elsewhere, and far away nobody helps by himself.
        Vector3 away = field.Center + new Vector3(0, 0, -100);
        field.Submit(new MoveEntitiesCommand(Blue, [engineer], field.Ground(away), field.Match.Simulation.CurrentTick));
        field.Run(700);
        progress = field.Entities.GetComponent<ConstructionSite>(site).ProgressTicks;
        Assert.Equal(0, field.Entities.GetComponent<SiteCrew>(site).Workers);
        field.Run(60);
        Assert.Equal(progress, field.Entities.GetComponent<ConstructionSite>(site).ProgressTicks);
        Assert.Equal(steel, field.Steel);

        field.Submit(new MoveEntitiesCommand(Blue, [engineer], field.Center, field.Match.Simulation.CurrentTick, shape: new() { Work = site }));
        field.Run(1000);
        Assert.True(field.Entities.HasComponent<CompletedBuilding>(site));
        Assert.Equal(steel - 20, field.Steel, 6);
    }

    [Fact]
    public void OneEngineerBuildsAWholeLine()
    {
        using var field = new FortificationTests.Field();
        EntityId[] sites = [.. Enumerable.Range(0, 4).Select(i => Site(field, BuildingIds.Trench, field.Center + new Vector3(i * 8, 0, 0)))];
        EntityId engineer = field.Unit(UnitIds.CombatEngineer, field.Center + new Vector3(0, 0, -6), Blue);
        field.Submit(new MoveEntitiesCommand(Blue, [engineer], field.Center, field.Match.Simulation.CurrentTick, shape: new() { Work = sites[0] }));
        field.Run(1300);
        Assert.All(sites, site => Assert.True(field.Entities.HasComponent<CompletedBuilding>(site)));
        Assert.False(field.Entities.HasComponent<FieldWorkOrder>(engineer));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnEngineerRepairsForHalfThePrice(bool paid)
    {
        using var field = new FortificationTests.Field();
        EntityId wall = field.Build(BuildingIds.BarrierWall, field.Center);
        field.Entities.SetComponent(wall, new HealthState(400, 800));
        EntityId engineer = field.Unit(UnitIds.CombatEngineer, field.Center + new Vector3(0, 0, -5), Blue), squad = field.Unit(UnitIds.RifleSquad, field.Center + new Vector3(5, 0, -5), Blue);
        InventoryId stock = field.Entities.GetComponent<InventoryStorage>(field.Match.GetBase(Blue).CommandCore).InventoryId;
        if (!paid) Assert.True(field.Match.Inventories.Remove(stock, ResourceIds.Steel, field.Steel).Succeeded);
        double steel = field.Steel;
        Assert.False(FieldWork.TryFindWork(field.Entities, squad, wall, Blue, out _));
        field.Submit(new MoveEntitiesCommand(Blue, [engineer, squad], field.Center, field.Match.Simulation.CurrentTick, shape: new() { Work = wall }));
        field.Run(170);
        Assert.Equal(paid ? 800 : 400, field.Entities.GetComponent<HealthState>(wall).Current, 6);
        if (paid) Assert.Equal(steel - 20 * .5 * .5, field.Steel, 6);
        Assert.Equal(!paid, field.Entities.HasComponent<FieldWorkOrder>(engineer));
    }

    [Theory]
    [InlineData(false, 160, true)]
    [InlineData(true, 160, false)]
    [InlineData(true, 100, true)]
    public void NetsHalveTheDistanceFromWhichAPositionIsSeen(bool nets, float distance, bool seen)
    {
        using var field = new FortificationTests.Field();
        EntityId trench = field.Build(BuildingIds.Trench, field.Center);
        field.Entities.DestroyEntity(field.Guard);
        EntityId squad = field.Unit(UnitIds.RifleSquad, field.Position(trench), Blue);
        field.Entities.SetComponent(squad, new FirePolicyState(FirePolicy.HoldFire));
        if (nets)
        {
            EntityId engineer = field.Unit(UnitIds.CombatEngineer, field.Center + new Vector3(0, 0, -5), Blue);
            field.Submit(new MoveEntitiesCommand(Blue, [engineer, squad], field.Center, field.Match.Simulation.CurrentTick, shape: new() { Work = trench, Camouflage = true }));
            field.Run(120);
            Assert.True(CamouflageNets.Covers(field.Entities, trench));
            Assert.False(field.Entities.HasComponent<FieldWorkOrder>(squad));
            field.Entities.DestroyEntity(engineer);
        }
        // The tank only looks, because a unit that is fired at would show itself.
        EntityId scout = field.Unit(UnitIds.MainBattleTank, field.VisibleFrom(trench, distance), Red);
        field.Entities.SetComponent(scout, new FirePolicyState(FirePolicy.HoldFire));
        float sight = field.Entities.GetComponent<VisualSensorState>(scout).RangeMeters;
        Assert.InRange(sight, 201, 319);
        field.Run(40);
        foreach (EntityId target in new[] { trench, squad })
            Assert.Equal(seen, field.Match.Intelligence.IsEntityCurrentlyIdentified(new FactionId((uint)Red.Value), target));

        if (!nets || seen) return;
        // Half of the position is gone, and so are the nets.
        field.Entities.SetComponent(trench, new HealthState(140, 300));
        field.Run(40);
        Assert.False(field.Entities.HasComponent<CamouflageNets>(trench));
        Assert.True(field.Match.Intelligence.IsEntityCurrentlyIdentified(new FactionId((uint)Red.Value), squad));
    }

    private static EntityId Site(FortificationTests.Field field, BuildingId building, Vector3 position)
    {
        position = ConstructionGrid.Snap(position, field.Match.Services.BuildingDefinitions[building], BuildingOrientation.North);
        field.Submit(new BuildCommand(Blue, building, position, BuildingOrientation.North, field.Match.GetBase(Blue).CommandCore, field.Match.Simulation.CurrentTick, playerGrid: true));
        field.Run(1);
        Assert.True(field.Match.Services.BuildingCommands.TryGetLastResult(Blue, out BuildCommandResult result));
        Assert.True(result.Accepted, $"{result.RejectionReason} {result.PlacementFailure}");
        return result.CreatedSite;
    }
}
