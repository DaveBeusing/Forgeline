using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class IntelligencePresentationTests
{
    private static readonly FactionId BlueFaction = new(1);
    private static readonly FactionId RedFaction = new(2);

    [Theory]
    [InlineData(10, 1u, true)]
    [InlineData(60, 1u, true)]
    [InlineData(10, 2u, true)]
    [InlineData(60, 2u, false)]
    public void ForeignConstructionSitesAreHiddenOutsideTheViewersSight(float distance, uint owner, bool visible)
    {
        // A site has an owner but gets its intelligence signature only when it is complete.
        var simulation = new SimulationCoordinator();
        var store = new FactionIntelligenceStore(new IntelligenceGridSettings { CellSizeMeters = 8 });
        var buffer = new PresentationSnapshotBuffer();
        simulation.RegisterSystem(new BattlefieldIntelligenceSystem(store));
        simulation.RegisterTickObserver(new PresentationExtractor(buffer, store, BlueFaction,
            new AxisAlignedBounds(new(-64, -1, -64), new(64, 1, 64))));
        EntityId sensor = simulation.Entities.CreateEntity(), site = simulation.Entities.CreateEntity();
        simulation.Entities.AddComponent(sensor, new WorldTransform(Vector3.Zero, Quaternion.Identity, Vector3.One));
        simulation.Entities.AddComponent(sensor, new VisualSensorState(BlueFaction, rangeMeters: 30));
        simulation.Entities.AddComponent(site, new WorldTransform(new(distance, 0, 0), Quaternion.Identity, Vector3.One));
        simulation.Entities.AddComponent(site, new VisualIdentity(1));
        simulation.Entities.AddComponent(site, new ControllableEntity(new PlayerId(owner), ControllableEntityCategory.Building));

        simulation.AdvanceOneTick();

        Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
        Assert.Equal(visible ? 1 : 0, snapshot.InstanceCount);
    }

    [Fact]
    public void AirDefenceReachIsShownOnlyForIdentifiedEnemies()
    {
        var simulation = new SimulationCoordinator();
        var store = new FactionIntelligenceStore(new IntelligenceGridSettings { CellSizeMeters = 8 });
        simulation.RegisterSystem(new BattlefieldIntelligenceSystem(store));
        EntityId Unit(float x, uint owner, UnitId unit)
        {
            EntityId entity = simulation.Entities.CreateEntity();
            simulation.Entities.AddComponent(entity, new WorldTransform(new(x, 0, 0), Quaternion.Identity, Vector3.One));
            simulation.Entities.AddComponent(entity, new UnitIdentity(unit, new FactionId(owner)));
            simulation.Entities.AddComponent(entity, new ControllableEntity(new PlayerId(owner), ControllableEntityCategory.Unit));
            simulation.Entities.AddComponent(entity, new IntelligenceSignature(new FactionId(owner), unit.Value));
            return entity;
        }
        EntityId own = Unit(0, 1, UnitIds.FlakTank), near = Unit(20, 2, UnitIds.FlakTank);
        Unit(25, 2, UnitIds.MainBattleTank);
        Unit(200, 2, UnitIds.FlakTank);
        simulation.Entities.AddComponent(own, new VisualSensorState(BlueFaction, rangeMeters: 30));
        var knowledge = new KnownAirDefence();
        StrategicAirDefenceReadModel[] AfterTicks(int count)
        {
            FactionIntelligenceSnapshot latest = store.Capture(BlueFaction);
            for (int tick = 0; tick < count; tick++)
            {
                simulation.AdvanceOneTick();
                latest = store.Capture(BlueFaction);
                knowledge.Observe(latest, position => store.GetTerrainState(BlueFaction, store.WorldToCell(position)) == IntelligenceState.Visible, 20);
            }
            return [.. knowledge.Capture(simulation.Entities, new PlayerId(1), latest).Where(static defence => defence.IsHostile)];
        }
        void Move(EntityId unit, float x) =>
            simulation.Entities.SetComponent(unit, new WorldTransform(new(x, 0, 0), Quaternion.Identity, Vector3.One));

        Assert.Equal([new(new(20, 0, 0), 350, true, true)], AfterTicks(1));

        // Out of sight the last place stays, however old the news is.
        Move(own, -300);
        Assert.Equal([new(new(20, 0, 0), 350, true, false)], AfterTicks(200));

        // The place is in sight again and empty, so the news is wrong and does not come back.
        Move(near, 150);
        Move(own, 0);
        Assert.Empty(AfterTicks(60));
        Move(own, -300);
        Assert.Empty(AfterTicks(60));

        // Until somebody sees it again.
        Move(own, 140);
        Assert.Equal([new(new(150, 0, 0), 350, true, true)], AfterTicks(1));
    }

    [Fact]
    public void EnemyRenderInstanceDisappearsWhenIdentificationIsLost()
    {
        var simulation = new SimulationCoordinator();
        var intelligenceStore =
            new FactionIntelligenceStore(
                new IntelligenceGridSettings
                {
                    CellSizeMeters = 16.0f
                });
        var intelligence =
            new BattlefieldIntelligenceSystem(
                intelligenceStore);
        var buffer =
            new PresentationSnapshotBuffer();

        simulation.RegisterSystem(intelligence);
        simulation.RegisterTickObserver(
            new PresentationExtractor(
                buffer,
                intelligenceStore,
                BlueFaction,
                new AxisAlignedBounds(
                    new Vector3(-64.0f, -1.0f, -64.0f),
                    new Vector3(64.0f, 1.0f, 64.0f))));

        EntityId sensor =
            simulation.Entities.CreateEntity();
        simulation.Entities.AddComponent(
            sensor,
            new WorldTransform(
                Vector3.Zero,
                Quaternion.Identity,
                Vector3.One));
        simulation.Entities.AddComponent(
            sensor,
            new VisualSensorState(
                BlueFaction,
                rangeMeters: 50.0f));

        EntityId enemy =
            simulation.Entities.CreateEntity();
        simulation.Entities.AddComponent(
            enemy,
            new WorldTransform(
                new Vector3(10.0f, 0.0f, 0.0f),
                Quaternion.Identity,
                Vector3.One));
        simulation.Entities.AddComponent(
            enemy,
            new VisualIdentity(1));
        simulation.Entities.AddComponent(
            enemy,
            new IntelligenceSignature(
                RedFaction,
                identityKey: 42));

        simulation.AdvanceOneTick();

        Assert.True(
            buffer.TryReadLatest(
                out PresentationSnapshot visible));
        Assert.Equal(
            1,
            visible.InstanceCount);
        Assert.Equal(
            enemy,
            visible.Instances[0].Entity);
        Assert.NotNull(
            visible.Intelligence);
        Assert.Contains(
            visible.Intelligence!.Cells,
            cell =>
                cell.State ==
                IntelligenceState.Visible);

        Assert.True(
            simulation.Entities.DestroyEntity(
                sensor));

        simulation.AdvanceOneTick();

        Assert.True(
            buffer.TryReadLatest(
                out PresentationSnapshot hidden));
        Assert.Equal(
            0,
            hidden.InstanceCount);
        Assert.NotNull(
            hidden.Intelligence);
        Assert.Contains(
            hidden.Intelligence!.Cells,
            cell =>
                cell.State ==
                IntelligenceState.Explored);
        Assert.Contains(
            hidden.Intelligence.Contacts,
            contact =>
                contact.ContactKey ==
                    IntelligenceContactKey.FromEntity(enemy) &&
                !contact.IsCurrent);
    }
}
