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
