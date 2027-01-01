using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Combat;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Logistics;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class VehicleDockingTests
{
    [Fact]
    public void BothHeadquartersLoadTrucksOnTheWayToTheFront()
    {
        using MatchRuntime match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 7), TestContext.Current.CancellationToken);
        EntityId west = match.GetBase(new(1)).CommandCore, east = match.GetBase(new(2)).CommandCore;
        Vector3 toEast = Vector3.Normalize(Flat(match.Simulation.Entities.GetComponent<WorldTransform>(east).Position - match.Simulation.Entities.GetComponent<WorldTransform>(west).Position));
        Assert.True(Vector3.Dot(Way(west), toEast) > 0.99f, $"{Way(west)}");
        Assert.True(Vector3.Dot(Way(east), toEast) < -0.99f, $"{Way(east)}");

        Vector3 Way(EntityId building) => Vector3.Transform(match.Simulation.Entities.GetComponent<BuildingLoadingDock>(building).Forward, match.Simulation.Entities.GetComponent<WorldTransform>(building).Rotation);
        static Vector3 Flat(Vector3 way) => way with { Y = 0 };
    }

    [Theory]
    [InlineData(0f, true, false, true)]
    [InlineData(1.5707964f, true, false, true)]
    [InlineData(1.5707964f, false, false, false)]
    [InlineData(0f, true, true, false)]
    public void EarlyReleaseUsesTheCompleteRotatedBodyAndRetainsTheFullClearanceMargin(float heading, bool clear, bool tilted, bool releases)
    {
        var fixture = new Fixture();
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit));
            var current = context.Entities.GetComponent<WorldTransform>(fixture.Truck);
            float offset = tilted ? 5 : (heading == 0 ? 1.6f : 3.2f) + 1 + (clear ? .05f : -.05f);
            fixture.SetTruck(new(visit.Pose.CorridorBounds.Maximum.X + offset, current.Position.Y, visit.Pose.Service.Z), heading, 0);
            if (tilted)
            {
                current = context.Entities.GetComponent<WorldTransform>(fixture.Truck);
                context.Entities.SetComponent(fixture.Truck, current with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .6f), Scale = new(3.2f, 40, 6.4f) });
            }
            context.Entities.SetComponent(fixture.Truck, visit with { Status = VehicleDockStatus.Exiting, LaneEntered = true, DepartureDistance = 999 });
            var before = context.Entities.GetComponent<WorldTransform>(fixture.Truck);
            Assert.Equal(releases, fixture.Docks.TryRelease(context.Entities, fixture.Truck, fixture.Building, visit.Generation));
            Assert.Equal(before, context.Entities.GetComponent<WorldTransform>(fixture.Truck));
            Assert.Equal(!releases, context.Entities.HasComponent<VehicleDockSlot>(fixture.Building));
        });
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void FullyDepartedOwnerCanReleasePastARearQueueWithoutGrantingNewEntry(bool clear, bool stale, bool releases)
    {
        var spatial = new SpatialGridIndex();
        var fixture = new Fixture(new VehicleDockingService(spatial: spatial));
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit));
            var initial = context.Entities.GetComponent<WorldTransform>(fixture.Truck);
            fixture.SetTruck(new(visit.Pose.CorridorBounds.Maximum.X + (clear ? 4.4f : 3.9f), initial.Position.Y, visit.Pose.Service.Z), MathF.PI / 2, 0);
            context.Entities.SetComponent(fixture.Truck, visit with { Status = VehicleDockStatus.Exiting, LaneEntered = true, DepartureDistance = 999 });
            var queuePose = new WorldTransform(visit.Pose.Service, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), new(3.2f, 2.4f, 6.4f));
            context.Entities.SetComponent(fixture.OtherTruck, queuePose);
            var presence = new SpatialPresence(new(1.6f, 1.2f, 3.2f), new(1, 0, SpatialMobility.Mobile));
            context.Entities.AddComponent(fixture.OtherTruck, presence);
            spatial.Upsert(presence.CreateEntry(fixture.OtherTruck, queuePose));
            var departed = context.Entities.GetComponent<WorldTransform>(fixture.Truck);
            Assert.Equal(releases, fixture.Docks.TryRelease(context.Entities, fixture.Truck, fixture.Building, visit.Generation + (stale ? 1UL : 0UL)));
            Assert.Equal(departed, context.Entities.GetComponent<WorldTransform>(fixture.Truck));
            Assert.Equal(queuePose, context.Entities.GetComponent<WorldTransform>(fixture.OtherTruck));
            Assert.Equal(!releases, context.Entities.HasComponent<VehicleDockSlot>(fixture.Building));
            if (releases)
            {
                Assert.Equal(0UL, context.Entities.GetComponent<VehicleDockVisit>(fixture.Truck).Generation);
                var next = context.Entities.CreateEntity();
                context.Entities.AddComponent(next, initial with { Position = visit.Pose.Entry - new Vector3(30, 0, 0) });
                context.Entities.AddComponent(next, GroundMovementState.Stationary(MathF.PI / 2));
                Assert.False(fixture.Docks.TryReserve(context, next, fixture.Building, new(1), out var nextVisit));
                Assert.Equal(VehicleDockBlockReason.Obstructed, nextVisit.Reason);
            }
        });
    }

    [Fact]
    public void AnUnreservedExitCannotAcquireAReleasedParkingDutyOrReleaseAnotherOwner()
    {
        var fixture = new Fixture();
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.OtherTruck, fixture.Building, new(1), out var owner));
            context.Entities.AddComponent(fixture.Truck, new VehicleDockVisit(fixture.Building, 0, VehicleDockStatus.Exiting,
                VehicleDockBlockReason.None, owner.Pose));
            Assert.True(fixture.Docks.Exit(context, fixture.Truck));
            Assert.False(context.Entities.HasComponent<VehicleDockVisit>(fixture.Truck));
            var slot = context.Entities.GetComponent<VehicleDockSlot>(fixture.Building);
            Assert.Equal(fixture.OtherTruck, slot.Truck);
            Assert.Equal(owner.Generation, slot.Generation);
        });
    }

    [Fact]
    public void ADepartedTruckThatIsLedBackIntoTheLaneDrivesOnInsteadOfWaitingForItself()
    {
        var fixture = new Fixture();
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.OtherTruck, fixture.Building, new(1), out var owner));
            context.Entities.AddComponent(fixture.Truck, new VehicleDockVisit(fixture.Building, 0, VehicleDockStatus.Exiting,
                VehicleDockBlockReason.None, owner.Pose) { ExitTurning = true, LaneEntered = true, DepartureDistance = 18 });
            context.Entities.AddComponent(fixture.Truck, new ControllableEntity(new(1), ControllableEntityCategory.Unit));
            fixture.SetTruck(owner.Pose.Exit, MathF.PI / 4, 0);
            Assert.True(fixture.Docks.Exit(context, fixture.Truck));
            Assert.False(context.Entities.HasComponent<VehicleDockVisit>(fixture.Truck));
            Assert.Equal(fixture.OtherTruck, context.Entities.GetComponent<VehicleDockSlot>(fixture.Building).Truck);
        });
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void ACompletePhysicalExitCanReleaseWithoutFinishingAnUnusedParkingWaypoint(bool clear, bool stale, bool releases)
    {
        var fixture = new Fixture();
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit));
            var current = context.Entities.GetComponent<WorldTransform>(fixture.Truck);
            var radius = current.Scale.Length() * .5f;
            var bounds = visit.Pose.CorridorBounds;
            var position = new Vector3(bounds.Maximum.X + (clear ? radius + 2 : radius * .5f), current.Position.Y, visit.Pose.Service.Z);
            fixture.SetTruck(position, .68524665f, 0);
            context.Entities.SetComponent(fixture.Truck, visit with { Status = VehicleDockStatus.Exiting, LaneEntered = true, DepartureDistance = 999 });
            var before = context.Entities.GetComponent<WorldTransform>(fixture.Truck);
            Assert.Equal(releases, fixture.Docks.TryRelease(context.Entities, fixture.Truck, fixture.Building, visit.Generation + (stale ? 1UL : 0UL)));
            Assert.Equal(before, context.Entities.GetComponent<WorldTransform>(fixture.Truck));
            Assert.Equal(!releases, context.Entities.HasComponent<VehicleDockSlot>(fixture.Building));
        });
    }

    [Theory]
    [InlineData(BuildingOrientation.North)]
    [InlineData(BuildingOrientation.East)]
    [InlineData(BuildingOrientation.South)]
    [InlineData(BuildingOrientation.West)]
    public void BuildingRotationPreservesLongitudinalFacadeLane(BuildingOrientation orientation)
    {
        var building = new WorldTransform(new(30, 0, 40), BuildingFootprint.GetRotation(orientation), Vector3.One);
        var truck = new WorldTransform(Vector3.Zero, Quaternion.Identity, new(3.2f, 2.4f, 6.4f));
        Assert.True(VehicleDockPose.TryCreate(new(new(0, 0, 14), Vector3.UnitX, 18), building, truck, out var pose));
        var actual = Vector3.Normalize(pose.Exit - pose.Entry);
        var expected = Vector3.Transform(Vector3.UnitX, building.Rotation);
        Assert.True(Vector3.Distance(actual, expected) < 0.0001f);
        Assert.True(Vector3.Distance((pose.Entry + pose.Exit) * 0.5f, pose.Service) < 0.0001f);
        Assert.Equal(3.2f, pose.HalfLength);
    }

    [Fact]
    public void InvalidGeometryAndNonfiniteVehicleDimensionsAreRejected()
    {
        var truck = WorldTransform.Identity with { Scale = new(float.NaN, 2, 6) };
        Assert.False(VehicleDockPose.TryCreate(new(new(0, 0, 14), Vector3.UnitX, 18), WorldTransform.Identity, truck, out _));
        Assert.False(new BuildingLoadingDock(new(0, 0, 14), Vector3.Zero, 18).IsValid);
        Assert.False(new BuildingLoadingDock(new(float.NaN, 0, 14), Vector3.UnitX, 18).IsValid);
    }

    [Theory]
    [InlineData(0.3f, 0, 0)]
    [InlineData(0, 0.2f, 0)]
    [InlineData(0, 0, 1)]
    public void RadiusHeadingOrMotionCannotAuthorizeService(float positionError, float headingError, float speed)
    {
        var fixture = new Fixture();
        fixture.SetTruck(new(positionError, 0, 14), MathF.PI / 2 + headingError, speed);
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out _));
            Assert.False(fixture.Docks.ObservePose(context, fixture.Truck, out _));
        });
    }

    [Fact]
    public void ExclusiveLaneRemainsOwnedUntilPhysicalExitAndRejectsStaleRelease()
    {
        var fixture = new Fixture();
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit));
            Assert.False(fixture.Docks.TryReserve(context, fixture.OtherTruck, fixture.Building, new(1), out var busy));
            Assert.Equal(VehicleDockStatus.Busy, busy.Status);
            Assert.False(fixture.Docks.TryRelease(context.Entities, fixture.Truck, fixture.Building, visit.Generation));
            fixture.SetTruck(new(100, 0, 100), MathF.PI / 2, 0);
            Assert.False(fixture.Docks.TryRelease(context.Entities, fixture.Truck, fixture.Building, visit.Generation + 1));
            Assert.True(fixture.Docks.TryRelease(context.Entities, fixture.Truck, fixture.Building, visit.Generation));
        });
    }

    [Fact]
    public void WrongOwnerCannotReserve()
    {
        var fixture = new Fixture();
        fixture.Step(context => Assert.False(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(2), out _)));
    }

    [Fact]
    public void LocalApproachAndExitUseContinuousMovementAndKeepTheLaneUntilClear()
    {
        var fixture = new Fixture();
        fixture.Simulation.RegisterSystem(new GroundMovementSystem());
        var movement = GroundMovement.CreateDefault();
        fixture.Simulation.Entities.AddComponent(fixture.Truck, movement);
        fixture.SetTruck(new(-45, movement.HeightOffset, 14), MathF.PI / 2, 0);
        bool docked = false;
        for (int i = 0; i < 2000 && !docked; i++)
        {
            var before = fixture.Simulation.Entities.GetComponent<WorldTransform>(fixture.Truck).Position;
            fixture.Step(context => docked = fixture.Docks.Approach(context, fixture.Truck, fixture.Building, new(1)));
            var after = fixture.Simulation.Entities.GetComponent<WorldTransform>(fixture.Truck).Position;
            Vector3 delta = after - before;
            Assert.True(delta.X * delta.X + delta.Z * delta.Z <= MathF.Pow(movement.MaximumSpeed / 20 + 0.001f, 2));
        }
        Assert.True(docked);
        Assert.True(fixture.Simulation.Entities.HasComponent<VehicleDockSlot>(fixture.Building));
        bool exited = false;
        for (int i = 0; i < 2000 && !exited; i++) fixture.Step(context => exited = fixture.Docks.Exit(context, fixture.Truck));
        Assert.True(exited);
        Assert.False(fixture.Simulation.Entities.HasComponent<VehicleDockSlot>(fixture.Building));
    }

    [Fact]
    public void ATruckWhoseVisitEndsBesideTheEntryLinesUpBeforeItDrivesThrough()
    {
        var fixture = new Fixture();
        fixture.Simulation.RegisterSystem(new GroundMovementSystem());
        var entities = fixture.Simulation.Entities;
        var movement = GroundMovement.CreateDefault();
        entities.AddComponent(fixture.Truck, movement);
        // Swinging in from the side of the building, three and a half metres off the lane.
        fixture.SetTruck(new(-26, movement.HeightOffset, 10.5f), MathF.PI / 2, 0);
        VehicleDockPose pose = default;
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit));
            pose = visit.Pose;
            Assert.False(fixture.Docks.Exit(context, fixture.Truck));
            Assert.Equal(pose.Entry, entities.GetComponent<MovementOrder>(fixture.Truck).WorldTarget);
        });
        bool exited = false;
        for (int i = 0; i < 2000 && !exited; i++)
        {
            fixture.Step(context => exited = fixture.Docks.Exit(context, fixture.Truck));
            var position = entities.GetComponent<WorldTransform>(fixture.Truck).Position;
            if (position.X > pose.Entry.X + 1 && position.X < pose.Exit.X)
                Assert.InRange(MathF.Abs(position.Z - pose.Entry.Z), 0, .5f);
        }
        Assert.True(exited);
        Assert.False(entities.HasComponent<VehicleDockSlot>(fixture.Building));
    }

    [Theory]
    [InlineData(40, 20)]
    [InlineData(100, 8)]
    public void SettlingNeedsDistinctTicksAndTransferConsumesPositiveTime(double rate, int durationTicks)
    {
        var fixture = new Fixture();
        ulong generation = 0;
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit));
            generation = visit.Generation;
            Assert.False(fixture.Docks.ObservePose(context, fixture.Truck, out _));
            Assert.False(fixture.Docks.ObservePose(context, fixture.Truck, out _));
        });
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.ObservePose(context, fixture.Truck, out _));
            Assert.False(fixture.Docks.CanTransfer(context, fixture.Truck, generation, 40, rate));
        });
        for (int i = 0; i < durationTicks - 1; i++) fixture.Step(context => Assert.False(fixture.Docks.CanTransfer(context, fixture.Truck, generation, 40, rate)));
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.CanTransfer(context, fixture.Truck, generation, 40, rate));
            VehicleDockingService.RecordTransfer(context, fixture.Truck, generation);
            Assert.False(fixture.Docks.CanTransfer(context, fixture.Truck, generation, 40, rate));
        });
    }

    [Fact]
    public void CancelledVisitDoesNotFreePhysicalOccupancyOrPermitAStaleTransfer()
    {
        var fixture = new Fixture();
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit));
            VehicleDockingService.Cancel(context.Entities, fixture.Truck);
            fixture.Docks.Cleanup(context.Entities);
            Assert.True(context.Entities.HasComponent<VehicleDockSlot>(fixture.Building));
            Assert.False(fixture.Docks.CanTransfer(context, fixture.Truck, visit.Generation, 20));
            Assert.False(fixture.Docks.TryReserve(context, fixture.OtherTruck, fixture.Building, new(1), out _));
            fixture.SetTruck(new(100, 0, 100), 0, 0);
            fixture.Docks.Cleanup(context.Entities);
            Assert.False(context.Entities.HasComponent<VehicleDockSlot>(fixture.Building));
        });
    }

    [Fact]
    public void RepeatedVisitsKeepMonotonicIdentityAndNoOrphanSlot()
    {
        var fixture = new Fixture();
        ulong previous = 0;
        for (int cycle = 0; cycle < 100; cycle++)
        {
            fixture.SetTruck(new(0, 0, 14), MathF.PI / 2, 0);
            fixture.Step(context =>
            {
                Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit));
                Assert.True(visit.Generation > previous);
                previous = visit.Generation;
                fixture.SetTruck(new(100, 0, 100), 0, 0);
                Assert.True(fixture.Docks.TryRelease(context.Entities, fixture.Truck, fixture.Building, visit.Generation));
                Assert.False(context.Entities.HasComponent<VehicleDockSlot>(fixture.Building));
                Assert.False(context.Entities.HasComponent<VehicleDockVisit>(fixture.Truck));
            });
        }
    }

    [Fact]
    public void ADepartedOwnerCannotBlockItsOwnReleaseThroughTheSpatialIndex()
    {
        var spatial = new SpatialGridIndex();
        var fixture = new Fixture(new VehicleDockingService(spatial: spatial));
        fixture.Simulation.Entities.AddComponent(fixture.Truck,
            new SpatialPresence(new(1.6f, 1.2f, 3.2f), new(1, 0, SpatialMobility.Mobile)));
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit));
            fixture.SetTruck(new(45, 0, 14), MathF.PI / 2, 0);
            spatial.Upsert(context.Entities.GetComponent<SpatialPresence>(fixture.Truck).CreateEntry(fixture.Truck,
                context.Entities.GetComponent<WorldTransform>(fixture.Truck)));
            Assert.True(fixture.Docks.TryRelease(context.Entities, fixture.Truck, fixture.Building, visit.Generation));
        });
    }

    [Fact]
    public void ADepartedTruckReleasesTheDockWhileOthersStandInTheLane()
    {
        var spatial = new SpatialGridIndex();
        var fixture = new Fixture(new VehicleDockingService(spatial: spatial));
        var entities = fixture.Simulation.Entities;
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit));
            entities.SetComponent(fixture.Truck, visit with
            { Status = VehicleDockStatus.Exiting, LaneEntered = true, ExitTurning = true });
            fixture.SetTruck(visit.Pose.Exit + new Vector3(visit.DepartureDistance, 0, 13), 0, 0);
            var squad = entities.CreateEntity();
            var transform = new WorldTransform(visit.Pose.Service, Quaternion.Identity, new(1.8f));
            var presence = new SpatialPresence(transform.Scale * .5f, new(1, 0, SpatialMobility.Mobile));
            entities.AddComponent(squad, transform);
            entities.AddComponent(squad, presence);
            spatial.Upsert(presence.CreateEntry(squad, transform));

            Assert.True(fixture.Docks.Exit(context, fixture.Truck));

            Assert.False(entities.HasComponent<VehicleDockSlot>(fixture.Building));
            Assert.False(entities.HasComponent<VehicleDockVisit>(fixture.Truck));
        });
    }

    [Fact]
    public void ATruckStalledWhileLeavingADockStepsAside()
    {
        var fixture = new Fixture();
        var entities = fixture.Simulation.Entities;
        entities.AddComponent(fixture.Truck, GroundMovement.CreateDefault());
        entities.AddComponent(fixture.Truck, new SupplyTruck(new InventoryId(1), new(1), 10, 10, 100, 100));
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit));
            entities.RemoveComponent<VehicleDockSlot>(fixture.Building);
            entities.SetComponent(fixture.Truck, visit with
            { Generation = 0, Status = VehicleDockStatus.Exiting, LaneEntered = true, ExitTurning = true, DepartureDistance = 20 });
            fixture.SetTruck(visit.Pose.Exit + Vector3.UnitX * 20, visit.Pose.Heading, 0);
            Assert.False(fixture.Docks.Exit(context, fixture.Truck));
        });
        var departure = entities.GetComponent<MovementOrder>(fixture.Truck);

        for (int tick = 0; tick <= 1200; tick++) fixture.Step(fixture.Docks.RelieveStalledUnits);

        Assert.True(entities.HasComponent<StalledUnitDetour>(fixture.Truck));
        Assert.NotEqual(departure.WorldTarget, entities.GetComponent<MovementOrder>(fixture.Truck).WorldTarget);
    }

    [Theory]
    [InlineData(1.5f, -3f, false)]
    [InlineData(1.5f, 2f, true)]
    [InlineData(-12f, 2f, false)]
    public void ATurnedOutTruckOnlyWaitsForObstaclesOnItsOutwardLeg(float along, float across, bool blocks)
    {
        var spatial = new SpatialGridIndex();
        var fixture = new Fixture(new VehicleDockingService(spatial: spatial));
        var entities = fixture.Simulation.Entities;
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit));
            Vector3 corner = visit.Pose.Exit + Vector3.UnitX * visit.DepartureDistance;
            entities.SetComponent(fixture.Truck, visit with
            { Status = VehicleDockStatus.Exiting, LaneEntered = true, ExitTurning = true });
            fixture.SetTruck(corner + Vector3.UnitZ * 1.2f, 0, 0);
            // The squad stands slightly further along the dock heading than the truck, or back in the lane.
            var squad = entities.CreateEntity();
            var transform = new WorldTransform(corner + new Vector3(along, 0, across), Quaternion.Identity, new(1.8f));
            var presence = new SpatialPresence(transform.Scale * .5f, new(1, 0, SpatialMobility.Mobile));
            entities.AddComponent(squad, transform);
            entities.AddComponent(squad, presence);
            spatial.Upsert(presence.CreateEntry(squad, transform));

            Assert.False(fixture.Docks.Exit(context, fixture.Truck));

            Assert.Equal(blocks ? VehicleDockBlockReason.ExitBlocked : VehicleDockBlockReason.None,
                entities.GetComponent<VehicleDockVisit>(fixture.Truck).Reason);
            Assert.Equal(!blocks, entities.HasComponent<MovementOrder>(fixture.Truck));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATruckIsNeverSentStraightOnThroughABuilding(bool buildingAhead)
    {
        VehicleDockVisit first = default;
        var open = new Fixture();
        open.Step(context => Assert.True(open.Docks.TryReserve(context, open.Truck, open.Building, new(1), out first)));
        Vector3 corner = first.Pose.Exit + Vector3.UnitX * first.DepartureDistance;
        var spatial = new SpatialGridIndex();
        var fixture = new Fixture(new VehicleDockingService(spatial: spatial));
        var entities = fixture.Simulation.Entities;
        // The first place to turn is taken, so the truck has to drive on to the next one.
        Stand(corner + new Vector3(-3.7f, 0, 9), 3);
        if (buildingAhead) Stand(corner + new Vector3(11, 0, 0), 6);
        fixture.Step(context =>
        {
            bool admitted = fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var next);

            Assert.Equal(!buildingAhead, admitted);
            if (admitted) Assert.True(next.DepartureDistance > first.DepartureDistance);
        });

        void Stand(Vector3 position, float size)
        {
            var building = entities.CreateEntity();
            var transform = new WorldTransform(position, Quaternion.Identity, new(size, 3, size));
            var presence = new SpatialPresence(transform.Scale * .5f, new(1, 0, SpatialMobility.Static));
            entities.AddComponent(building, transform);
            entities.AddComponent(building, presence);
            spatial.Upsert(presence.CreateEntry(building, transform));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DepartingTruckDrivesOnWhenItsTurningAreaBecameOccupied(bool parkedBesideExit, bool blockedAhead)
    {
        var spatial = new SpatialGridIndex();
        var fixture = new Fixture(new VehicleDockingService(spatial: spatial));
        var entities = fixture.Simulation.Entities;
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit));
            Vector3 corner = visit.Pose.Exit + Vector3.UnitX * visit.DepartureDistance;
            entities.SetComponent(fixture.Truck, visit with { Status = VehicleDockStatus.Exiting, LaneEntered = true });
            fixture.SetTruck(corner, visit.Pose.Heading, 0);
            // Parked clear of the service lane, but where the departing truck would turn.
            if (parkedBesideExit) Park(corner + new Vector3(-3.7f, 0, 9));
            if (blockedAhead) Park(corner + new Vector3(9, 0, 0));

            Assert.False(fixture.Docks.Exit(context, fixture.Truck));

            var departing = entities.GetComponent<VehicleDockVisit>(fixture.Truck);
            bool drivesOn = parkedBesideExit && !blockedAhead;
            Assert.Equal(!drivesOn, departing.ExitTurning);
            Assert.Equal(drivesOn, departing.DepartureDistance > visit.DepartureDistance);
            if (drivesOn)
            {
                Vector3 target = entities.GetComponent<MovementOrder>(fixture.Truck).WorldTarget;
                Assert.True(target.X > corner.X + 1);
                Assert.Equal(corner.Z, target.Z, 3);
            }
        });

        void Park(Vector3 position)
        {
            var parked = entities.CreateEntity();
            var transform = new WorldTransform(position, Quaternion.Identity, new(2.6f, 1.8f, 5));
            var presence = new SpatialPresence(transform.Scale * .5f, new(1, 0, SpatialMobility.Mobile));
            entities.AddComponent(parked, transform);
            entities.AddComponent(parked, presence);
            spatial.Upsert(presence.CreateEntry(parked, transform));
        }
    }

    [Fact]
    public void AStalledUnitStepsAsideAndThenContinuesItsJourney()
    {
        var fixture = new Fixture();
        var entities = fixture.Simulation.Entities;
        var start = new Vector3(200, 0, 200);
        var goal = new Vector3(500, 0, 200);
        fixture.SetTruck(start, 0, 0);
        entities.AddComponent(fixture.Truck, GroundMovement.CreateDefault());
        entities.AddComponent(fixture.Truck, new SupplyTruck(new InventoryId(1), new(1), 10, 10, 100, 100));
        // Another truck stands in the way of the first evasive direction.
        entities.SetComponent(fixture.OtherTruck, entities.GetComponent<WorldTransform>(fixture.OtherTruck) with { Position = start + new Vector3(0, 0, 9) });
        entities.AddComponent(fixture.OtherTruck, GroundMovement.CreateDefault());

        // Replanning alternates between a waypoint and a pending path without moving the truck.
        for (int tick = 0; tick < VehicleDockingService.StallTicks; tick++)
            fixture.Step(context =>
            {
                var journey = new MovementOrder(new(1), goal, SimulationTick.Zero, SimulationTick.Zero);
                Assert.False(entities.HasComponent<StalledUnitDetour>(fixture.Truck));
                VehicleDockingService.Put(entities, fixture.Truck, journey with { WorldTarget = start + Vector3.UnitX * (tick % 7) });
                VehicleDockingService.Put(entities, fixture.Truck, new NavigationRouteState(journey, null!, 0, SimulationTick.Zero));
                fixture.Docks.RelieveStalledUnits(context);
            });
        fixture.Step(fixture.Docks.RelieveStalledUnits);

        var detour = entities.GetComponent<MovementOrder>(fixture.Truck);
        Assert.Equal(MovementOrderKind.LocalApproach, detour.Kind);
        Assert.True(Vector3.Distance(detour.WorldTarget, start + new Vector3(0, 0, 9)) > 10);
        fixture.Step(context => Assert.False(fixture.Docks.Approach(context, fixture.Truck, fixture.Building, new(1))));
        Assert.Equal(detour, entities.GetComponent<MovementOrder>(fixture.Truck));

        // A repeated order to the same destination does not cancel the detour.
        VehicleDockingService.Put(entities, fixture.Truck, new MovementOrder(new(1), goal, fixture.Simulation.CurrentTick, fixture.Simulation.CurrentTick));
        fixture.Step(fixture.Docks.RelieveStalledUnits);
        Assert.Equal(detour, entities.GetComponent<MovementOrder>(fixture.Truck));

        // It could not turn that way, so the next free direction follows.
        for (int tick = 0; tick < 200; tick++) fixture.Step(fixture.Docks.RelieveStalledUnits);
        Assert.NotEqual(detour.WorldTarget, entities.GetComponent<MovementOrder>(fixture.Truck).WorldTarget);
        fixture.SetTruck(entities.GetComponent<MovementOrder>(fixture.Truck).WorldTarget, 0, 0);
        for (int tick = 0; tick < 200; tick++) fixture.Step(fixture.Docks.RelieveStalledUnits);
        var resumed = entities.GetComponent<MovementOrder>(fixture.Truck);
        Assert.Equal((goal, MovementOrderKind.Strategic), (resumed.WorldTarget, resumed.Kind));
        Assert.False(entities.HasComponent<StalledUnitDetour>(fixture.Truck));
    }

    [Theory]
    [InlineData(12, false)]
    [InlineData(1, true)]
    public void ATruckStalledBehindItsFormationContinuesAlone(float slotDistance, bool staysInFormation)
    {
        var fixture = new Fixture();
        var entities = fixture.Simulation.Entities;
        var start = new Vector3(200, 0, 200);
        var goal = new Vector3(500, 0, 200);
        fixture.SetTruck(start, 0, 0);
        entities.AddComponent(fixture.Truck, GroundMovement.CreateDefault());
        entities.AddComponent(fixture.Truck, new SupplyTruck(new InventoryId(1), new(1), 10, 10, 100, 100));
        var group = entities.CreateEntity();
        entities.AddComponent(group, new MovementGroupOrder(new(1), goal, FormationTemplate.Column, SimulationTick.Zero, SimulationTick.Zero));
        entities.AddComponent(fixture.Truck, new MovementGroupMember(group));
        entities.AddComponent(fixture.Truck, new MovementOrder(new(1), start + Vector3.UnitX * slotDistance,
            SimulationTick.Zero, SimulationTick.Zero, MovementOrderKind.FormationLocal));

        for (int tick = 0; tick <= VehicleDockingService.StallTicks; tick++) fixture.Step(fixture.Docks.RelieveStalledUnits);

        var order = entities.GetComponent<MovementOrder>(fixture.Truck);
        Assert.Equal(staysInFormation, entities.HasComponent<MovementGroupMember>(fixture.Truck));
        Assert.Equal(staysInFormation ? MovementOrderKind.FormationLocal : MovementOrderKind.Strategic, order.Kind);
        if (!staysInFormation) Assert.Equal(goal, order.WorldTarget);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TroopsAreAskedAsideLaterThanTrucks(bool truck)
    {
        var fixture = new Fixture();
        var entities = fixture.Simulation.Entities;
        var start = new Vector3(200, 0, 200);
        fixture.SetTruck(start, 0, 0);
        entities.AddComponent(fixture.Truck, GroundMovement.CreateDefault());
        if (truck) entities.AddComponent(fixture.Truck, new SupplyTruck(new InventoryId(1), new(1), 10, 10, 100, 100));
        else if (entities.HasComponent<CargoTransport>(fixture.Truck)) entities.RemoveComponent<CargoTransport>(fixture.Truck);
        VehicleDockingService.Put(entities, fixture.Truck, new MovementOrder(new(1), start + Vector3.UnitX * 300, SimulationTick.Zero, SimulationTick.Zero));

        for (int tick = 0; tick <= VehicleDockingService.StallTicks; tick++) fixture.Step(fixture.Docks.RelieveStalledUnits);
        Assert.Equal(truck, entities.HasComponent<StalledUnitDetour>(fixture.Truck));
        if (truck) return;
        for (int tick = 0; tick <= VehicleDockingService.StallTicks * 2; tick++) fixture.Step(fixture.Docks.RelieveStalledUnits);
        Assert.True(entities.HasComponent<StalledUnitDetour>(fixture.Truck));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATruckThatBrieflyLosesItsOrderOnTheWayToItsDockStillCountsAsStalled(bool hasAPlaceInTheQueue)
    {
        var fixture = new Fixture();
        var entities = fixture.Simulation.Entities;
        fixture.SetTruck(new(200, 0, 200), 0, 0);
        entities.AddComponent(fixture.Truck, GroundMovement.CreateDefault());
        VehicleDockingService.Put(entities, fixture.Truck, new VehicleDockVisit(fixture.Building, 0, VehicleDockStatus.Approaching,
            VehicleDockBlockReason.None, default));
        entities.AddComponent(fixture.Truck, new SupplyTruck(new InventoryId(1), new(1), 10, 10, 100, 100));
        var approach = new MovementOrder(new(1), new(300, 0, 200), SimulationTick.Zero, SimulationTick.Zero);

        if (hasAPlaceInTheQueue)
            entities.AddComponent(fixture.Truck, new VehicleQueueMotion(approach.WorldTarget, approach.WorldTarget, 0, EntityId.Invalid, 5, 1));

        // The planner withdraws the order and gives the same one again. Right after that the truck has not tried to move yet.
        for (int tick = 0; tick <= VehicleDockingService.StallTicks; tick++)
        {
            if (tick % 100 == 98) entities.RemoveComponent<MovementOrder>(fixture.Truck);
            else VehicleDockingService.Put(entities, fixture.Truck, approach);
            entities.SetComponent(fixture.Truck, GroundMovementState.Stationary(0) with
            { Status = tick % 100 is 98 or 99 ? GroundMovementStatus.Idle : GroundMovementStatus.TacticallyPaused });
            fixture.Step(fixture.Docks.RelieveStalledUnits);
        }

        Assert.True(entities.HasComponent<StalledUnitDetour>(fixture.Truck));
    }

    [Fact]
    public void ABuildingAcrossTheWayOutOfADockDoesNotHoldTheTruckForGood()
    {
        var spatial = new SpatialGridIndex();
        var fixture = new Fixture(new VehicleDockingService(spatial: spatial));
        var entities = fixture.Simulation.Entities;
        entities.AddComponent(fixture.Truck, GroundMovement.CreateDefault());
        entities.AddComponent(fixture.Truck, new SupplyTruck(new InventoryId(1), new(1), 10, 10, 100, 100));
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit));
            entities.RemoveComponent<VehicleDockSlot>(fixture.Building);
            entities.SetComponent(fixture.Truck, visit with
            { Generation = 0, Status = VehicleDockStatus.Exiting, LaneEntered = true, DepartureDistance = 60 });
            fixture.SetTruck(visit.Pose.Exit + Vector3.UnitX * 20, visit.Pose.Heading, 0);
            Assert.False(fixture.Docks.Exit(context, fixture.Truck));
        });
        // Somebody has built right in front of it in the meantime.
        Vector3 truck = entities.GetComponent<WorldTransform>(fixture.Truck).Position;
        EntityId plant = entities.CreateEntity();
        var place = new WorldTransform(truck + Vector3.UnitX * (3.5f + 9), Quaternion.Identity, new(18, 10, 18));
        entities.AddComponent(plant, place);
        entities.AddComponent(plant, new SpatialPresence(new(9, 5, 9), new SpatialEntryMetadata(1, 1, SpatialMobility.Static)));
        spatial.Upsert(entities.GetComponent<SpatialPresence>(plant).CreateEntry(plant, place));

        for (int tick = 0; tick <= 1200; tick++) fixture.Step(fixture.Docks.RelieveStalledUnits);

        Assert.True(entities.HasComponent<StalledUnitDetour>(fixture.Truck));
        Assert.True(entities.GetComponent<MovementOrder>(fixture.Truck).WorldTarget.X < truck.X + 1);

        // The way is still closed afterwards. The truck gives up this way out and plans a new one.
        for (int tick = 0; tick < 6_000 && entities.HasComponent<VehicleDockVisit>(fixture.Truck); tick++)
            fixture.Step(context =>
            {
                fixture.Docks.RelieveStalledUnits(context);
                if (!entities.HasComponent<StalledUnitDetour>(fixture.Truck)) fixture.Docks.Exit(context, fixture.Truck);
            });
        Assert.False(entities.HasComponent<VehicleDockVisit>(fixture.Truck));
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(2.5f, false)]
    public void ATruckBetweenTwoBuildingsRollsStraightOut(float room, bool leaves)
    {
        var spatial = new SpatialGridIndex();
        var fixture = new Fixture(new VehicleDockingService(spatial: spatial));
        var entities = fixture.Simulation.Entities;
        fixture.SetTruck(new(300, 0, 300), .1f, 0);
        entities.AddComponent(fixture.Truck, GroundMovement.CreateDefault());
        entities.AddComponent(fixture.Truck, new ControllableEntity(new(1), ControllableEntityCategory.Unit));
        entities.AddComponent(fixture.Truck, new SupplyTruck(new InventoryId(1), new(1), 10, 10, 100, 100));
        entities.AddComponent(fixture.Truck, new MovementOrder(new(1), new(600, 0, 300), SimulationTick.Zero, new(1)));
        foreach (int side in new[] { -1, 1 })
        {
            EntityId wall = entities.CreateEntity();
            entities.AddComponent(wall, new WorldTransform(new(300 + side * (room + 10), 0, 300), Quaternion.Identity, Vector3.One));
            entities.AddComponent(wall, new SpatialPresence(new(10, 6, 60), new SpatialEntryMetadata(1, 1, SpatialMobility.Static)));
            spatial.Upsert(entities.GetComponent<SpatialPresence>(wall).CreateEntry(wall, entities.GetComponent<WorldTransform>(wall)));
        }

        for (int tick = 0; tick <= VehicleDockingService.StallTicks; tick++) fixture.Step(fixture.Docks.RelieveStalledUnits);

        Assert.Equal(leaves, entities.TryGetComponent(fixture.Truck, out StalledUnitDetour detour));
        if (!leaves) return;
        // Ahead first: a truck that turns towards its destination would only hit the wall again.
        Assert.Equal(300, detour.Detour.WorldTarget.X, 3);
        Assert.True(detour.Detour.WorldTarget.Z > 303);
    }

    [Fact]
    public void ATruckThatLostItsJobInTheBayLeavesItAhead()
    {
        var spatial = new SpatialGridIndex();
        var fixture = new Fixture(new VehicleDockingService(spatial: spatial));
        var entities = fixture.Simulation.Entities;
        entities.AddComponent(fixture.Building, new SpatialPresence(new(12, 6, 12), new SpatialEntryMetadata(1, 1, SpatialMobility.Static)));
        spatial.Upsert(entities.GetComponent<SpatialPresence>(fixture.Building).CreateEntry(fixture.Building, WorldTransform.Identity));
        entities.AddComponent(fixture.Truck, GroundMovement.CreateDefault());
        entities.AddComponent(fixture.Truck, new ControllableEntity(new(1), ControllableEntityCategory.Unit));
        entities.AddComponent(fixture.Truck, new SupplyTruck(new InventoryId(1), new(1), 10, 10, 100, 100));
        entities.AddComponent(fixture.OtherTruck, new ControllableEntity(new(1), ControllableEntityCategory.Unit));
        Assert.True(VehicleDockPose.TryCreate(entities.GetComponent<BuildingLoadingDock>(fixture.Building), WorldTransform.Identity,
            entities.GetComponent<WorldTransform>(fixture.Truck), out VehicleDockPose pose));
        entities.AddComponent(fixture.OtherTruck, new VehicleDockVisit(fixture.Building, 0, VehicleDockStatus.Blocked, VehicleDockBlockReason.Obstructed, pose));

        for (int tick = 0; tick <= VehicleDockingService.StallTicks; tick++) fixture.Step(fixture.Docks.RelieveStalledUnits);

        var order = entities.GetComponent<MovementOrder>(fixture.Truck);
        Assert.Equal(MathF.PI / 2, order.TargetHeadingRadians!.Value, 3);
        Assert.Equal(14, order.WorldTarget.Z, 3);
        Assert.True(order.WorldTarget.X > pose.Exit.X);
    }

    [Theory]
    [InlineData(-60, true)]
    [InlineData(-900, false)]
    public void OnlyAUnitNearTheBayLeavesThroughIt(float place, bool leaves)
    {
        var fixture = new Fixture();
        var entities = fixture.Simulation.Entities;
        fixture.SetTruck(new(place, 0, 14), MathF.PI / 2, 0);
        entities.AddComponent(fixture.Truck, GroundMovement.CreateDefault());
        entities.AddComponent(fixture.Truck, new ControllableEntity(new(1), ControllableEntityCategory.Unit));
        entities.AddComponent(fixture.OtherTruck, new ControllableEntity(new(1), ControllableEntityCategory.Unit));
        Assert.True(VehicleDockPose.TryCreate(entities.GetComponent<BuildingLoadingDock>(fixture.Building), WorldTransform.Identity,
            entities.GetComponent<WorldTransform>(fixture.Truck), out VehicleDockPose pose));

        // The other truck waits beyond the unit, so its lane reaches that far. A wide place in a queue keeps the ground around the unit.
        entities.AddComponent(fixture.OtherTruck, new VehicleDockVisit(fixture.Building, 0, VehicleDockStatus.Blocked,
            VehicleDockBlockReason.Obstructed, pose with { ApproachStart = new Vector3(place - 50, 0, 14) }));
        EntityId waiting = entities.CreateEntity();
        entities.AddComponent(waiting, new WorldTransform(new(place, 0, 200), Quaternion.Identity, new(3, 3, 90)));
        entities.AddComponent(waiting, new VehicleQueueHolding(fixture.Building, new(place, 0, 14), default, default));

        for (int tick = 0; tick <= VehicleDockingService.StallTicks; tick++) fixture.Step(fixture.Docks.RelieveStalledUnits);

        Assert.Equal(leaves, entities.TryGetComponent(fixture.Truck, out StalledUnitDetour detour));
        if (leaves) Assert.True(detour.Detour.WorldTarget.X > pose.Exit.X);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void AnEngineerWithoutAJobLeavesTheLaneForGood(bool working, bool leaves)
    {
        var fixture = new Fixture();
        var entities = fixture.Simulation.Entities;
        entities.AddComponent(fixture.Truck, GroundMovement.CreateDefault());
        entities.AddComponent(fixture.Truck, new ControllableEntity(new(1), ControllableEntityCategory.Unit));
        entities.AddComponent(fixture.Truck, new UnitIdentity(UnitIds.CombatEngineer, new(1)));
        if (working) entities.AddComponent(fixture.Truck, new FieldWorkOrder());
        entities.AddComponent(fixture.OtherTruck, new ControllableEntity(new(1), ControllableEntityCategory.Unit));
        WorldTransform start = entities.GetComponent<WorldTransform>(fixture.Truck);
        Assert.True(VehicleDockPose.TryCreate(entities.GetComponent<BuildingLoadingDock>(fixture.Building), WorldTransform.Identity, start, out VehicleDockPose pose));
        entities.AddComponent(fixture.OtherTruck, new VehicleDockVisit(fixture.Building, 0, VehicleDockStatus.Blocked, VehicleDockBlockReason.Obstructed, pose));

        // Its last attack move ended here and renews its final step again and again.
        entities.AddComponent(fixture.Truck, new CombatOrderState(CombatOrderKind.AttackMove, new(1), EntityId.Invalid, start.Position, true,
            start.Position, 80, FormationTemplate.Compact, SimulationTick.Zero, SimulationTick.Zero));
        VehicleDockingService.Put(entities, fixture.Truck, new MovementOrder(new(1), start.Position, SimulationTick.Zero, SimulationTick.Zero));

        for (int tick = 0; tick <= VehicleDockingService.StallTicks; tick++) fixture.Step(fixture.Docks.RelieveStalledUnits);

        Assert.Equal(leaves, entities.TryGetComponent(fixture.Truck, out StalledUnitDetour detour));
        if (!leaves) return;
        Assert.Equal(detour.Detour.WorldTarget, detour.Resume.WorldTarget);
        Assert.Equal(detour.Detour.WorldTarget, entities.GetComponent<CombatOrderState>(fixture.Truck).Destination);
    }

    [Theory]
    [InlineData(GroundMovementStatus.TacticallyPaused, true)]
    [InlineData(GroundMovementStatus.Arrived, false)]
    public void ATruckStoppedOnTheWayToItsQueuePlaceStepsAside(GroundMovementStatus status, bool stepsAside)
    {
        var fixture = new Fixture();
        var entities = fixture.Simulation.Entities;
        var start = new Vector3(200, 0, 200);
        fixture.SetTruck(start, 0, 0);
        entities.AddComponent(fixture.Truck, GroundMovement.CreateDefault());
        entities.AddComponent(fixture.Truck, new SupplyTruck(new InventoryId(1), new(1), 10, 10, 100, 100));
        VehicleDockingService.Put(entities, fixture.Truck, new VehicleQueueMotion(start, start, 0, EntityId.Invalid, 10, 1));
        VehicleDockingService.Put(entities, fixture.Truck, new MovementOrder(new(1), start + Vector3.UnitX * 20,
            SimulationTick.Zero, SimulationTick.Zero, MovementOrderKind.LocalApproach));
        for (int tick = 0; tick <= VehicleDockingService.StallTicks; tick++)
            fixture.Step(context =>
            {
                VehicleDockingService.Put(entities, fixture.Truck, GroundMovementState.Stationary() with { Status = status });
                fixture.Docks.RelieveStalledUnits(context);
            });
        Assert.Equal(stepsAside, entities.HasComponent<StalledUnitDetour>(fixture.Truck));
    }

    [Fact]
    public void ATruckThatOnlyCirclesInFrontOfItsQueuePlaceStepsAside()
    {
        var fixture = new Fixture();
        var entities = fixture.Simulation.Entities;
        var start = new Vector3(200, 0, 200);
        fixture.SetTruck(start, 0, 0);
        entities.AddComponent(fixture.Truck, GroundMovement.CreateDefault());
        entities.AddComponent(fixture.Truck, new SupplyTruck(new InventoryId(1), new(1), 10, 10, 100, 100));
        VehicleDockingService.Put(entities, fixture.Truck, new VehicleQueueMotion(start, start, 0, EntityId.Invalid, 10, 1));
        VehicleDockingService.Put(entities, fixture.Truck, new MovementOrder(new(1), start + Vector3.UnitX * 20,
            SimulationTick.Zero, SimulationTick.Zero, MovementOrderKind.LocalApproach));
        for (int tick = 0; tick <= 2 * VehicleDockingService.StallTicks; tick++)
        {
            int stalled = tick;
            fixture.Step(context =>
            {
                if (entities.HasComponent<StalledUnitDetour>(fixture.Truck)) return;
                // The circle is wider than the distance within which a truck counts as standing still.
                fixture.SetTruck(start + new Vector3(MathF.Cos(stalled * .05f), 0, MathF.Sin(stalled * .05f)) * 4, 0, 1);
                VehicleDockingService.Put(entities, fixture.Truck, GroundMovementState.Stationary() with { Status = GroundMovementStatus.Stuck, StalledTicks = stalled });
                fixture.Docks.RelieveStalledUnits(context);
            });
        }
        Assert.True(entities.HasComponent<StalledUnitDetour>(fixture.Truck));
    }

    [Fact]
    public void AGuardNeverWaitsInALoadingDock()
    {
        var fixture = new Fixture();
        var entities = fixture.Simulation.Entities;
        entities.AddComponent(fixture.OtherTruck, GroundMovement.CreateDefault());
        Assert.True(VehicleDockPose.TryCreate(entities.GetComponent<BuildingLoadingDock>(fixture.Building), WorldTransform.Identity,
            entities.GetComponent<WorldTransform>(fixture.OtherTruck), out VehicleDockPose pose));
        foreach (Vector3 wanted in new[] { pose.Service, pose.Exit, pose.Entry - Vector3.UnitX * 20 })
        {
            Assert.True(fixture.Docks.TryFindGuardPlace(entities, fixture.OtherTruck, wanted, out Vector3 place));
            Assert.True(MathF.Abs(place.Z - pose.Service.Z) >= 9 || place.X < pose.Entry.X - 40 || place.X > pose.Exit.X + 12, $"{wanted} {place}");
        }
        Vector3 free = pose.Service + new Vector3(0, 0, 60);
        Assert.True(fixture.Docks.TryFindGuardPlace(entities, fixture.OtherTruck, free, out Vector3 unchanged));
        Assert.Equal(free, unchanged);
    }

    [Fact]
    public void PoseLossDuringServiceRequiresNewSettlingAndServiceTime()
    {
        var fixture = new Fixture();
        ulong generation = 0;
        fixture.Step(context => { Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit)); generation = visit.Generation; fixture.Docks.ObservePose(context, fixture.Truck, out _); });
        fixture.Step(context => Assert.False(fixture.Docks.CanTransfer(context, fixture.Truck, generation, 20)));
        fixture.SetTruck(new(1, 0, 14), MathF.PI / 2, 0);
        fixture.Step(context => Assert.False(fixture.Docks.CanTransfer(context, fixture.Truck, generation, 20)));
        fixture.SetTruck(new(0, 0, 14), MathF.PI / 2, 0);
        fixture.Step(context => Assert.False(fixture.Docks.CanTransfer(context, fixture.Truck, generation, 20)));
        fixture.Step(context => Assert.False(fixture.Docks.CanTransfer(context, fixture.Truck, generation, 20)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DepletedHealthBlocksServiceBeforeEntityRemoval(bool destroyTruck)
    {
        var fixture = new Fixture();
        ulong generation = 0;
        fixture.Step(context => { Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit)); generation = visit.Generation; });
        fixture.Simulation.Entities.AddComponent(destroyTruck ? fixture.Truck : fixture.Building, new HealthState(0, 100));
        fixture.Step(context => Assert.False(fixture.Docks.CanTransfer(context, fixture.Truck, generation, 20)));
    }

    [Fact]
    public void SettlingAtServiceNeverOrdersADetourToEntry()
    {
        var fixture = new Fixture();
        fixture.Simulation.Entities.AddComponent(fixture.Truck, GroundMovement.CreateDefault());
        fixture.Step(context =>
        {
            Assert.False(fixture.Docks.Approach(context, fixture.Truck, fixture.Building, new(1)));
            var order = context.Entities.GetComponent<MovementOrder>(fixture.Truck);
            Assert.Equal(new Vector3(0, 0, 14), order.WorldTarget);
            Assert.Equal(MovementOrderKind.LocalApproach, order.Kind);
        });
        fixture.Step(context => Assert.False(fixture.Docks.Approach(context, fixture.Truck, fixture.Building, new(1))));
        fixture.Step(context => Assert.True(fixture.Docks.Approach(context, fixture.Truck, fixture.Building, new(1))));
    }

    [Fact]
    public void PhysicalObstructionPreventsReservationAndNeverTimesOut()
    {
        var spatial = new SpatialGridIndex();
        var fixture = new Fixture(new VehicleDockingService(spatial: spatial));
        var blocker = fixture.Simulation.Entities.CreateEntity();
        var transform = new WorldTransform(new(5, 0, 14), Quaternion.Identity, Vector3.One);
        var presence = new SpatialPresence(new(2, 2, 2), new(1, 0, SpatialMobility.Static));
        fixture.Simulation.Entities.AddComponent(blocker, transform);
        fixture.Simulation.Entities.AddComponent(blocker, presence);
        spatial.Upsert(presence.CreateEntry(blocker, transform));
        for (int tick = 0; tick < 120; tick++)
            fixture.Step(context =>
            {
                Assert.False(fixture.Docks.Approach(context, fixture.Truck, fixture.Building, new(1)));
                Assert.False(context.Entities.HasComponent<MovementOrder>(fixture.Truck));
                Assert.False(context.Entities.HasComponent<VehicleDockSlot>(fixture.Building));
            });
        fixture.Simulation.Entities.SetComponent(blocker, transform with { Position = new(100, 0, 100) });
        spatial.Upsert(presence.CreateEntry(blocker, fixture.Simulation.Entities.GetComponent<WorldTransform>(blocker)));
        fixture.Step(context => Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out _)));
    }

    [Fact]
    public void MapEdgeRejectsAnOtherwiseValidServicePoint()
    {
        var fixture = new Fixture(new VehicleDockingService(terrain: new BoundedTerrain()));
        fixture.Step(context =>
        {
            Assert.False(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out _));
            Assert.False(context.Entities.HasComponent<VehicleDockSlot>(fixture.Building));
        });
    }

    private sealed class BoundedTerrain : ITerrainQuery
    {
        public AxisAlignedBounds WorldBounds => new(new(-10, -10, -10), new(20, 10, 30));
        public bool TrySampleHeight(float worldX, float worldZ, out float height) { height = 0; return true; }
        public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal) { normal = Vector3.UnitY; return true; }
    }

    [Fact]
    public void ArrivalToleranceStillCompletesTheRequestedBodyHeading()
    {
        var fixture = new Fixture();
        var movement = GroundMovement.CreateDefault();
        fixture.Simulation.Entities.AddComponent(fixture.Truck, movement);
        fixture.SetTruck(new(0.105f, movement.HeightOffset, 14), 0, 0);
        fixture.Simulation.Entities.AddComponent(fixture.Truck,
            new MovementOrder(new(1), new(0, movement.HeightOffset, 14), SimulationTick.Zero, new(1), MovementOrderKind.LocalApproach, MathF.PI / 2));
        fixture.Simulation.RegisterSystem(new GroundMovementSystem());
        for (int tick = 0; tick < 60; tick++) fixture.Step(_ => { });
        var state = fixture.Simulation.Entities.GetComponent<GroundMovementState>(fixture.Truck);
        Assert.True(MathF.Abs(state.HeadingRadians - MathF.PI / 2) <= MathF.PI / 90);
        Assert.False(fixture.Simulation.Entities.HasComponent<MovementOrder>(fixture.Truck));
        Assert.True(Vector3.Distance(fixture.Simulation.Entities.GetComponent<WorldTransform>(fixture.Truck).Position,
            new Vector3(0, movement.HeightOffset, 14)) <= 0.11f);
    }

    [Fact]
    public void CoarseBlockedEntryUsesAFreeApproachWithoutMovingTheAuthoredDock()
    {
        var settings = new WorldGridSettings { ChunkSizeMeters = 256, HeightSamplesPerSide = 33 };
        var terrain = new TerrainWorld(settings, [new TerrainChunk(new(0, 0),
            new TerrainHeightfield(33, 256, new float[33 * 33]))]);
        var buildingBounds = new AxisAlignedBounds(new(54, -1, 54), new(74, 8, 74));
        var navigation = new HierarchicalNavigationSystem(new HierarchicalPathfinder(NavigationWorld.Build(terrain,
            [buildingBounds], new NavigationGridSettings { CellSizeMeters = 32 },
            new NavigationSectorSettings { SectorSizeCells = 4 })));
        var spatial = new SpatialGridIndex();
        var fixture = new Fixture(new VehicleDockingService(terrain, spatial, navigation));
        var transform = new WorldTransform(new(64, 0, 64), Quaternion.Identity, Vector3.One);
        fixture.Simulation.Entities.SetComponent(fixture.Building, transform);
        var presence = new SpatialPresence(new(10, 4, 10), new(1, 0, SpatialMobility.Static));
        fixture.Simulation.Entities.AddComponent(fixture.Building, presence);
        spatial.Upsert(presence.CreateEntry(fixture.Building, transform));
        var movement = GroundMovement.CreateDefault();
        fixture.Simulation.Entities.AddComponent(fixture.Truck, movement);
        fixture.Simulation.Entities.AddComponent(fixture.Truck, new NavigationAgent(NavigationMovementClass.Wheeled));
        fixture.SetTruck(new(120, movement.HeightOffset, 120), 0, 0);
        fixture.Simulation.RegisterSystem(navigation);
        fixture.Simulation.RegisterSystem(new GroundMovementSystem(terrain, spatial));
        VehicleDockPose reserved = default;
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit));
            reserved = visit.Pose;
            Assert.NotNull(reserved.ApproachStart);
            Assert.Equal(new Vector3(64, movement.HeightOffset, 78), reserved.Service);
            Assert.True(MathF.Abs(reserved.Entry.X - 42.8f) < 0.001f);
        });
        bool docked = false;
        for (int tick = 0; tick < 2000 && !docked; tick++)
            fixture.Step(context => docked = fixture.Docks.Approach(context, fixture.Truck, fixture.Building, new(1)));
        Assert.True(docked, fixture.Simulation.Entities.GetComponent<VehicleDockVisit>(fixture.Truck).ToString());
        Assert.Equal(reserved, fixture.Simulation.Entities.GetComponent<VehicleDockVisit>(fixture.Truck).Pose);
    }

    [Fact]
    public void AuthoredServicePointsMatchTheLoadingSocketsAndRealTruckLengths()
    {
        var buildings = InitialBuildingDefinitions.CreateCatalog();
        var units = DirectorateContent.CreateUnitCatalog();
        var depot = buildings[BuildingIds.SupplyDepot];
        var supplyDock = Assert.IsType<BuildingLoadingDock>(depot.LoadingDock);
        foreach (var truck in new[] { UnitIds.CargoTruck, UnitIds.SupplyTruck })
        {
            float halfLength = units[truck].VisualScale.Z * 0.5f;
            Assert.True(MathF.Abs(-0.14f * depot.Footprint.Width - supplyDock.ServicePosition.X) <= halfLength + 0.001f);
            Assert.True(MathF.Abs(0.26f * depot.Footprint.Width - supplyDock.ServicePosition.X) <= halfLength + 0.001f);
        }
        var ammunition = buildings[BuildingIds.AmmunitionPlant];
        Assert.Equal(-0.25f * ammunition.Footprint.Width,
            Assert.IsType<BuildingLoadingDock>(ammunition.LoadingDock).ServicePosition.X);
    }

    [Fact]
    public void DistantArrivalTravelsOutsideTheLaneBeforeClaimingTheBay()
    {
        var fixture = new Fixture();
        fixture.Simulation.Entities.AddComponent(fixture.Truck, GroundMovement.CreateDefault());
        fixture.SetTruck(new(100, 0, 100), 0, 0);
        fixture.Step(context => Assert.False(fixture.Docks.Approach(context, fixture.Truck, fixture.Building, new(1))));
        Assert.False(fixture.Simulation.Entities.HasComponent<VehicleDockSlot>(fixture.Building));
        var staged = fixture.Simulation.Entities.GetComponent<VehicleDockVisit>(fixture.Truck);
        Assert.Equal(0UL, staged.Generation);
        var move = fixture.Simulation.Entities.GetComponent<MovementOrder>(fixture.Truck);
        Assert.False((staged.Pose with { ApproachStart = null }).Contains(move.WorldTarget, 0));
        fixture.SetTruck(move.WorldTarget, 0, 0);
        fixture.Step(context => Assert.False(fixture.Docks.Approach(context, fixture.Truck, fixture.Building, new(1))));
        Assert.False(fixture.Simulation.Entities.HasComponent<VehicleDockSlot>(fixture.Building));
        var entry = fixture.Simulation.Entities.GetComponent<VehicleQueueEntry>(fixture.Truck);
        fixture.SetTruck(entry.Target, entry.Heading, 0);
        fixture.Step(context => Assert.False(fixture.Docks.Approach(context, fixture.Truck, fixture.Building, new(1))));
        Assert.Equal(fixture.Truck, fixture.Simulation.Entities.GetComponent<VehicleDockSlot>(fixture.Building).Truck);
    }

    [Fact]
    public void SecondArrivalCanAdvanceOutsideAnOccupiedBayButNeverEnterItsLane()
    {
        var fixture = new Fixture();
        fixture.Simulation.RegisterSystem(new GroundMovementSystem());
        var entities = fixture.Simulation.Entities;
        entities.AddComponent(fixture.OtherTruck, GroundMovement.CreateDefault());
        entities.AddComponent(fixture.OtherTruck, GroundMovementState.Stationary(0));
        entities.SetComponent(fixture.OtherTruck, entities.GetComponent<WorldTransform>(fixture.OtherTruck) with { Position = new(100, 0, 14) });
        fixture.Step(context => Assert.False(fixture.Docks.Approach(context, fixture.OtherTruck, fixture.Building, new(1))));
        var move = entities.GetComponent<MovementOrder>(fixture.OtherTruck);
        fixture.Step(context => Assert.False(fixture.Docks.Approach(context, fixture.OtherTruck, fixture.Building, new(1))));
        Assert.Equal(move, entities.GetComponent<MovementOrder>(fixture.OtherTruck));
        fixture.Step(context => Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out _)));
        for (int tick = 0; tick < 200; tick++)
        {
            fixture.Step(context => Assert.False(fixture.Docks.Approach(context, fixture.OtherTruck, fixture.Building, new(1))));
            var slot = entities.GetComponent<VehicleDockSlot>(fixture.Building);
            Vector3 position = entities.GetComponent<WorldTransform>(fixture.OtherTruck).Position;
            Assert.False(slot.Pose.Contains(position, 0));
        }
        Assert.Equal(VehicleDockStatus.Busy, entities.GetComponent<VehicleDockVisit>(fixture.OtherTruck).Status);
        Assert.True(entities.HasComponent<VehicleQueueEntry>(fixture.OtherTruck));
        Assert.Equal(fixture.Truck, entities.GetComponent<VehicleDockSlot>(fixture.Building).Truck);
    }

    [Fact]
    public void SweptApproachUsesRoundedCornersWithoutAcceptingARealIntersection()
    {
        var pose = new VehicleDockPose(Vector3.Zero, new(10, 0, 0), new(20, 0, 0), MathF.PI / 2, 3.2f, 1.6f, new(-16, 0, 0));
        Assert.False(pose.IntersectsLane(new AxisAlignedBounds(new(-18.5f, -1, -4.8f), new(-18, 1, -4.3f))));
        Assert.True(pose.IntersectsLane(new AxisAlignedBounds(new(-18.5f, -1, -4.3f), new(-18, 1, -3.8f))));
    }

    [Theory]
    [InlineData(0, 1, BuildingOrientation.North)]
    [InlineData(1, 0, BuildingOrientation.East)]
    [InlineData(0, -1, BuildingOrientation.South)]
    [InlineData(-1, 0, BuildingOrientation.West)]
    public void LoadingFacadeFacesTheSelectedAccessSide(float x, float z, BuildingOrientation expected)
    {
        var dock = new BuildingLoadingDock(new(0, 0, 14), Vector3.UnitX, 12);
        Assert.Equal(expected, dock.OrientationToward(new(x, 0, z)));
    }

    [Theory]
    [InlineData(11, BuildingOrientation.North)]
    [InlineData(11, BuildingOrientation.East)]
    [InlineData(11, BuildingOrientation.South)]
    [InlineData(11, BuildingOrientation.West)]
    [InlineData(12, BuildingOrientation.North)]
    [InlineData(12, BuildingOrientation.East)]
    [InlineData(12, BuildingOrientation.South)]
    [InlineData(12, BuildingOrientation.West)]
    public void ProductionSpawnsPreserveTheEntireLoadingLane(uint buildingId, BuildingOrientation orientation)
    {
        var building = DirectorateContent.CreateBuildingCatalog()[new BuildingId(buildingId)];
        var transform = new WorldTransform(Vector3.Zero, BuildingFootprint.GetRotation(orientation), Vector3.One);
        Assert.True(VehicleDockPose.TryCreate(Assert.IsType<BuildingLoadingDock>(building.LoadingDock), transform,
            WorldTransform.Identity with { Scale = new(3.4f, 2.5f, 6.8f) }, out var pose));
        Vector3 spawn = Vector3.Transform(building.UnitSpawnOffset, transform.Rotation);
        // Helicopters and aircraft stand on their own places and never leave a factory.
        foreach (var unit in DirectorateContent.CreateUnitCatalog().Definitions.Where(static unit => unit.RequiredProductionCapability is not (UnitProductionCapability.Air or UnitProductionCapability.Runway)))
        {
            float radius = MathF.Sqrt(unit.VisualScale.X * unit.VisualScale.X + unit.VisualScale.Z * unit.VisualScale.Z) * 0.5f;
            Vector3 half = new(radius, unit.VisualScale.Y * 0.5f, radius);
            Assert.False(pose.IntersectsLane(new AxisAlignedBounds(spawn - half, spawn + half)), $"{buildingId}/{orientation}: {unit.Id}");
        }
    }

    [Fact]
    public void NearbyOutwardStagingAvoidsAnotherTripBehindAStaticNeighbor()
    {
        var settings = new WorldGridSettings { ChunkSizeMeters = 512, HeightSamplesPerSide = 33 };
        var terrain = new TerrainWorld(settings, [new TerrainChunk(new(0, 0),
            new TerrainHeightfield(33, 512, new float[33 * 33]))]);
        var sourceBounds = new AxisAlignedBounds(new(268, -1, 246), new(288, 8, 266));
        var neighborBounds = new AxisAlignedBounds(new(198, -1, 246), new(218, 8, 266));
        var navigation = new HierarchicalNavigationSystem(new HierarchicalPathfinder(NavigationWorld.Build(terrain,
            [sourceBounds, neighborBounds], new NavigationGridSettings { CellSizeMeters = 32 },
            new NavigationSectorSettings { SectorSizeCells = 4 })));
        var spatial = new SpatialGridIndex();
        var fixture = new Fixture(new VehicleDockingService(terrain, spatial, navigation));
        var entities = fixture.Simulation.Entities;
        var sourceTransform = new WorldTransform(new(278, 0, 256), Quaternion.Identity, Vector3.One);
        entities.SetComponent(fixture.Building, sourceTransform);
        var presence = new SpatialPresence(new(10, 4, 10), new(1, 0, SpatialMobility.Static));
        entities.AddComponent(fixture.Building, presence);
        spatial.Upsert(presence.CreateEntry(fixture.Building, sourceTransform));
        var neighbor = entities.CreateEntity();
        var neighborTransform = new WorldTransform(new(208, 0, 256), Quaternion.Identity, Vector3.One);
        entities.AddComponent(neighbor, neighborTransform);
        entities.AddComponent(neighbor, presence);
        spatial.Upsert(presence.CreateEntry(neighbor, neighborTransform));
        var movement = GroundMovement.CreateDefault();
        entities.AddComponent(fixture.Truck, movement);
        entities.AddComponent(fixture.Truck, new NavigationAgent(NavigationMovementClass.Wheeled));
        fixture.SetTruck(new(400, movement.HeightOffset, 400), 0, 0);
        fixture.Simulation.RegisterSystem(navigation);
        fixture.Simulation.RegisterSystem(new GroundMovementSystem(terrain, spatial));
        fixture.Step(context => Assert.False(fixture.Docks.Approach(context, fixture.Truck, fixture.Building, new(1))));
        var pose = entities.GetComponent<VehicleDockVisit>(fixture.Truck).Pose;
        Assert.True(pose.ApproachStart.HasValue);
        var staging = pose.ApproachStart.GetValueOrDefault();
        Assert.True(staging.Z > pose.Service.Z + 24);
        Assert.True(Vector3.Distance(staging, pose.Entry) < 48);
        Assert.False((pose with { ApproachStart = null }).Contains(staging, pose.HalfLength));
        Assert.False(entities.HasComponent<VehicleDockSlot>(fixture.Building));
        bool docked = false;
        for (int tick = 0; tick < 2000 && !docked; tick++)
            fixture.Step(context => docked = fixture.Docks.Approach(context, fixture.Truck, fixture.Building, new(1)));
        Assert.True(docked, entities.GetComponent<VehicleDockVisit>(fixture.Truck).ToString());
    }
    [Fact]
    public void BusyArrivalKeepsItsSafeWaitingPointUntilTheBayCanBeClaimed()
    {
        var fixture = new Fixture();
        var entities = fixture.Simulation.Entities;
        var movement = GroundMovement.CreateDefault();
        entities.AddComponent(fixture.OtherTruck, movement);
        entities.AddComponent(fixture.OtherTruck, GroundMovementState.Stationary(0));
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var owner));
            var extended = owner.Pose with { ApproachStart = new(-64, 0, 14) };
            entities.SetComponent(fixture.Truck, owner with { Pose = extended });
            var slot = entities.GetComponent<VehicleDockSlot>(fixture.Building);
            entities.SetComponent(fixture.Building, slot with { Pose = extended });
            Assert.False(fixture.Docks.Approach(context, fixture.OtherTruck, fixture.Building, new(1)));
        });
        var waitingPoint = entities.GetComponent<VehicleDockVisit>(fixture.OtherTruck).Pose.ApproachStart;
        Assert.True(waitingPoint.HasValue);
        entities.SetComponent(fixture.OtherTruck, entities.GetComponent<WorldTransform>(fixture.OtherTruck) with
        { Position = waitingPoint.GetValueOrDefault() });
        fixture.Step(context => Assert.False(fixture.Docks.Approach(context, fixture.OtherTruck, fixture.Building, new(1))));
        var queued = entities.GetComponent<VehicleQueueEntry>(fixture.OtherTruck);
        entities.SetComponent(fixture.OtherTruck, entities.GetComponent<WorldTransform>(fixture.OtherTruck) with
        { Position = queued.Target, Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, queued.Heading) });
        entities.SetComponent(fixture.OtherTruck, GroundMovementState.Stationary(queued.Heading));
        fixture.Step(context => Assert.False(fixture.Docks.Approach(context, fixture.OtherTruck, fixture.Building, new(1))));
        Assert.Equal(queued.Target, entities.GetComponent<VehicleQueueEntry>(fixture.OtherTruck).Target);
        Assert.Equal(fixture.Truck, entities.GetComponent<VehicleDockSlot>(fixture.Building).Truck);
        fixture.SetTruck(new(100, 0, 100), 0, 0);
        fixture.Step(context =>
        {
            var owner = entities.GetComponent<VehicleDockVisit>(fixture.Truck);
            Assert.True(fixture.Docks.TryRelease(entities, fixture.Truck, fixture.Building, owner.Generation));
            Assert.False(fixture.Docks.Approach(context, fixture.OtherTruck, fixture.Building, new(1)));
            Assert.Equal(fixture.OtherTruck, entities.GetComponent<VehicleDockSlot>(fixture.Building).Truck);
        });
    }
    [Fact]
    public void NeighboringBuildingsDoNotAllocateTheSameOutsideStop()
    {
        var fixture = new Fixture();
        var entities = fixture.Simulation.Entities;
        var movement = GroundMovement.CreateDefault();
        entities.AddComponent(fixture.Truck, movement);
        entities.AddComponent(fixture.OtherTruck, movement);
        entities.AddComponent(fixture.OtherTruck, GroundMovementState.Stationary(0));
        fixture.SetTruck(new(100, 0, 100), 0, 0);
        entities.SetComponent(fixture.OtherTruck, entities.GetComponent<WorldTransform>(fixture.OtherTruck) with { Position = new(140, 0, 100) });
        fixture.Step(context => Assert.False(fixture.Docks.Approach(context, fixture.Truck, fixture.Building, new(1))));
        var first = entities.GetComponent<VehicleDockVisit>(fixture.Truck).Pose.ApproachStart;
        Assert.True(first.HasValue);
        EntityId neighbor = entities.CreateEntity();
        entities.AddComponent(neighbor, new WorldTransform(new(first.GetValueOrDefault().X * 2, 0, 28),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI), Vector3.One));
        entities.AddComponent(neighbor, new CompletedBuilding(BuildingIds.StorageDepot, new(1), SimulationTick.Zero));
        entities.AddComponent(neighbor, entities.GetComponent<BuildingLoadingDock>(fixture.Building));
        fixture.Step(context => Assert.False(fixture.Docks.Approach(context, fixture.OtherTruck, neighbor, new(1))));
        var second = entities.GetComponent<VehicleDockVisit>(fixture.OtherTruck).Pose.ApproachStart;
        Assert.True(second.HasValue);
        Assert.True(Vector3.Distance(first.GetValueOrDefault(), second.GetValueOrDefault()) > movement.SeparationRadius * 2);
        Assert.False(entities.HasComponent<VehicleDockSlot>(fixture.Building));
        Assert.False(entities.HasComponent<VehicleDockSlot>(neighbor));
    }
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void AuthorizedDockApproachTakesMotionOwnershipFromFormationWithoutChangingOtherMembers(bool far, bool authorized)
    {
        var fixture = new Fixture();
        var entities = fixture.Simulation.Entities;
        EntityId group = entities.CreateEntity();
        entities.AddComponent(fixture.Truck, GroundMovement.CreateDefault());
        entities.AddComponent(fixture.Truck, new ControllableEntity(new(1), ControllableEntityCategory.Unit));
        entities.AddComponent(fixture.Truck, new MovementGroupMember(group));
        entities.AddComponent(fixture.Truck, new FormationMovementConstraint(2));
        entities.AddComponent(fixture.OtherTruck, new MovementGroupMember(group));
        entities.AddComponent(fixture.OtherTruck, new FormationMovementConstraint(2));
        if (far) fixture.SetTruck(new(100, 0, 100), 0, 0);
        fixture.Step(context => fixture.Docks.Approach(context, fixture.Truck, fixture.Building, new(authorized ? 1UL : 2UL)));
        Assert.Equal(!authorized, entities.HasComponent<MovementGroupMember>(fixture.Truck));
        Assert.Equal(!authorized, entities.HasComponent<FormationMovementConstraint>(fixture.Truck));
        Assert.Equal(group, entities.GetComponent<MovementGroupMember>(fixture.OtherTruck).Group);
        Assert.Equal(2, entities.GetComponent<FormationMovementConstraint>(fixture.OtherTruck).MaximumSpeed);
        Assert.True(entities.IsAlive(group));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StagingAdmissionLetsAnExistingOverlapClearButPreventsNewEntry(bool startsInside)
    {
        var spatial = new SpatialGridIndex();
        var fixture = new Fixture(new VehicleDockingService(spatial: spatial));
        var entities = fixture.Simulation.Entities;
        fixture.Simulation.RegisterSystem(new GroundMovementSystem());
        entities.AddComponent(fixture.Truck, new SpatialPresence(new(1.6f, 1.2f, 3.2f), new(1, 0, SpatialMobility.Mobile)));
        fixture.Step(context => Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out _)));
        var slot = entities.GetComponent<VehicleDockSlot>(fixture.Building);
        var lane = slot.Pose;
        var inventories = new InventoryStore();
        var cargo = new CargoTransportSystem(new LogisticsNetwork(), inventories);
        Vector3 initial = lane.Exit + new Vector3(startsInside ? 14.2f : 18, 1, startsInside ? 5 : 0);
        EntityId waiting = SupplyTruckFactory.Create(entities, inventories, initial, new(1), cargo);
        float heading = startsInside ? 1.9553907f : -MathF.PI / 2;
        entities.SetComponent(waiting, new WorldTransform(initial, Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading), new(3.4f, 2.5f, 6.8f)));
        entities.SetComponent(waiting, GroundMovementState.Stationary(heading));
        Vector3 target = startsInside ? lane.Exit + new Vector3(24, 1, 1.5f) : lane.Service + Vector3.UnitY;
        entities.AddComponent(waiting, new VehicleDockVisit(fixture.Building, 0, VehicleDockStatus.Busy,
            VehicleDockBlockReason.Obstructed, lane with { ApproachStart = target }));
        spatial.Upsert(entities.GetComponent<SpatialPresence>(waiting).CreateEntry(waiting, entities.GetComponent<WorldTransform>(waiting)));
        if (startsInside)
        {
            fixture.Step(context => Assert.False(fixture.Docks.ObservePose(context, fixture.Truck, out _)));
            fixture.Step(context => Assert.False(fixture.Docks.ObservePose(context, fixture.Truck, out _)));
        }
        entities.AddComponent(waiting, new MovementOrder(new(1), target, fixture.Simulation.CurrentTick, fixture.Simulation.CurrentTick));
        for (int tick = 0; tick < 60; tick++) fixture.Step(_ => { });
        Vector3 final = entities.GetComponent<WorldTransform>(waiting).Position;
        spatial.Upsert(entities.GetComponent<SpatialPresence>(waiting).CreateEntry(waiting, entities.GetComponent<WorldTransform>(waiting)));
        if (startsInside)
        {
            Assert.True(final.X > initial.X + 4, $"A staged occupant could not clear the lane: {initial} -> {final}.");
            fixture.Step(context => Assert.False(fixture.Docks.ObservePose(context, fixture.Truck, out _)));
            fixture.Step(context => Assert.True(fixture.Docks.ObservePose(context, fixture.Truck, out _)));
        }
        else
        {
            Assert.True(final.X >= lane.CorridorBounds.Maximum.X + 3.4f - .01f);
            Assert.Equal(GroundMovementStatus.TacticallyPaused, entities.GetComponent<GroundMovementState>(waiting).Status);
        }
        Assert.Equal(slot, entities.GetComponent<VehicleDockSlot>(fixture.Building));
    }

    [Theory]
    [InlineData(28, true)]
    [InlineData(84, false)]
    public void NeighboringBaysSerializeOverlappingExitsAndPreserveIndependentService(float buildingZ, bool conflicts)
    {
        var fixture = new Fixture();
        fixture.Simulation.RegisterSystem(new GroundMovementSystem());
        var entities = fixture.Simulation.Entities;
        var neighbor = entities.CreateEntity();
        entities.AddComponent(neighbor, new WorldTransform(new(50, 0, buildingZ),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI), Vector3.One));
        entities.AddComponent(neighbor, new CompletedBuilding(BuildingIds.StorageDepot, new(1), SimulationTick.Zero));
        entities.AddComponent(neighbor, entities.GetComponent<BuildingLoadingDock>(fixture.Building));
        var other = new WorldTransform(new(50, 0, buildingZ - 14),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2), new(3.2f, 2.4f, 6.4f));
        entities.SetComponent(fixture.OtherTruck, other);
        ulong generation = 0;
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var owner));
            generation = owner.Generation;
            Assert.Equal(!conflicts, fixture.Docks.TryReserve(context, fixture.OtherTruck, neighbor, new(1), out _));
        });
        Assert.Equal(fixture.Truck, entities.GetComponent<VehicleDockSlot>(fixture.Building).Truck);
        if (!conflicts)
        {
            Assert.Equal(fixture.OtherTruck, entities.GetComponent<VehicleDockSlot>(neighbor).Truck);
            return;
        }
        Assert.False(entities.HasComponent<VehicleDockSlot>(neighbor));
        var outside = other with { Position = new(40, 0, 14) };
        var inside = other with { Position = new(32, 0, 14) };
        entities.AddComponent(fixture.OtherTruck, GroundMovement.CreateDefault());
        entities.AddComponent(fixture.OtherTruck, GroundMovementState.Stationary(-MathF.PI / 2));
        entities.SetComponent(fixture.OtherTruck, outside);
        entities.AddComponent(fixture.OtherTruck, new MovementOrder(new(1), inside.Position,
            fixture.Simulation.CurrentTick, fixture.Simulation.CurrentTick));
        for (int tick = 0; tick < 40; tick++) fixture.Step(_ => { });
        float stoppedX = entities.GetComponent<WorldTransform>(fixture.OtherTruck).Position.X;
        Assert.True(stoppedX < outside.Position.X);
        Assert.True(stoppedX >= entities.GetComponent<VehicleDockSlot>(fixture.Building).Pose.CorridorBounds.Maximum.X + other.Scale.Z * .5f - .001f);
        entities.SetComponent(fixture.OtherTruck, inside);
        entities.SetComponent(fixture.OtherTruck, GroundMovementState.Stationary(MathF.PI / 2));
        entities.SetComponent(fixture.OtherTruck, new MovementOrder(new(1), outside.Position,
            fixture.Simulation.CurrentTick, fixture.Simulation.CurrentTick));
        for (int tick = 0; tick < 40; tick++) fixture.Step(_ => { });
        Assert.True(entities.GetComponent<WorldTransform>(fixture.OtherTruck).Position.X > 37);
        fixture.SetTruck(new(100, 0, 300), 0, 0);
        Assert.True(fixture.Docks.TryRelease(entities, fixture.Truck, fixture.Building, generation));
        fixture.Step(context => Assert.True(fixture.Docks.TryReserve(context, fixture.OtherTruck, neighbor, new(1), out _)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DepartureChecksRemainingLaneWithoutWaitingForAnObstacleBehind(bool ahead)
    {
        var spatial = new SpatialGridIndex();
        var fixture = new Fixture(new VehicleDockingService(spatial: spatial));
        fixture.Step(context =>
        {
            Assert.True(fixture.Docks.TryReserve(context, fixture.Truck, fixture.Building, new(1), out var visit));
            fixture.SetTruck(visit.Pose.Exit + Vector3.UnitX, MathF.PI / 2, 0);
            var obstacle = context.Entities.CreateEntity();
            var pose = new WorldTransform(visit.Pose.Exit + Vector3.UnitX * (ahead ? 6 : -4), Quaternion.Identity, new(2, 2, 2));
            var presence = new SpatialPresence(Vector3.One, new(1, 0, SpatialMobility.Mobile));
            context.Entities.AddComponent(obstacle, pose);
            context.Entities.AddComponent(obstacle, presence);
            spatial.Upsert(presence.CreateEntry(obstacle, pose));
            Assert.False(fixture.Docks.Exit(context, fixture.Truck));
            Assert.Equal(!ahead, context.Entities.HasComponent<MovementOrder>(fixture.Truck));
            Assert.Equal(fixture.Truck, context.Entities.GetComponent<VehicleDockSlot>(fixture.Building).Truck);
            Assert.Equal(visit.Generation, context.Entities.GetComponent<VehicleDockVisit>(fixture.Truck).Generation);
        });
    }

    private sealed class Fixture : ISimulationSystem
    {
        private Action<SimulationContext>? _action;
        public Fixture(VehicleDockingService? docking = null)
        {
            Docks = docking ?? new VehicleDockingService();
            Simulation.RegisterSystem(this);
            Building = Simulation.Entities.CreateEntity();
            Simulation.Entities.AddComponent(Building, WorldTransform.Identity);
            Simulation.Entities.AddComponent(Building, new CompletedBuilding(BuildingIds.StorageDepot, new(1), SimulationTick.Zero));
            Simulation.Entities.AddComponent(Building, new BuildingLoadingDock(new(0, 0, 14), Vector3.UnitX, 18));
            Truck = Simulation.Entities.CreateEntity();
            Simulation.Entities.AddComponent(Truck, new WorldTransform(new(0, 0, 14), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), new(3.2f, 2.4f, 6.4f)));
            Simulation.Entities.AddComponent(Truck, GroundMovementState.Stationary(MathF.PI / 2));
            OtherTruck = Simulation.Entities.CreateEntity();
            Simulation.Entities.AddComponent(OtherTruck, new WorldTransform(new(100, 0, 100), Quaternion.Identity, new(3.2f, 2.4f, 6.4f)));
        }
        public SimulationCoordinator Simulation { get; } = new();
        public VehicleDockingService Docks { get; }
        public EntityId Truck { get; }
        public EntityId OtherTruck { get; }
        public EntityId Building { get; }
        public SimulationPhase Phase => SimulationPhase.Logistics;
        public void Execute(SimulationContext context) => _action!(context);
        public void Step(Action<SimulationContext> action) { _action = action; Simulation.AdvanceOneTick(); }
        public void SetTruck(Vector3 position, float heading, float speed)
        {
            Simulation.Entities.SetComponent(Truck, Simulation.Entities.GetComponent<WorldTransform>(Truck) with { Position = position, Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading) });
            Simulation.Entities.SetComponent(Truck, GroundMovementState.Stationary(heading) with { Velocity = new(speed, 0, 0) });
        }
    }
}
