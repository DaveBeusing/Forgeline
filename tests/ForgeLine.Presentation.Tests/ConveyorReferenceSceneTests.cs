using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class ConveyorReferenceSceneTests
{
    [Fact]
    public void GalleryShowsEveryModuleOnTheGround()
    {
        VisualReferenceScene scene = Create(VisualReferenceSceneKind.ConveyorModules);
        var shown = Conveyors(scene).Select(feature => feature.Placement.Module).ToHashSet();
        foreach (ConveyorModule module in ConveyorReferenceScene.GalleryModules) Assert.Contains(module, shown);
        Assert.Contains(ConveyorModule.Endcap, shown);
        // A raised crossing is built from ramps and a raised belt.
        Assert.Contains(Conveyors(scene), feature => feature.Placement is { Module: ConveyorModule.Standard, Tier: 1 });
    }

    [Fact]
    public void StatesComeFromTheRunningMatch()
    {
        var shown = Conveyors(Create(VisualReferenceSceneKind.ConveyorStates)).Select(feature => feature.State).ToArray();
        // Two pieces were destroyed and one of them was repaired again.
        Assert.Single(shown, "destroyed");
        var states = shown.ToHashSet();
        string[] expected = ["flowing", "congested", "disconnected", "blocked", "idle_no_input", "damaged", "critical",
            "destroyed", "structural_intact"];
        Assert.Empty(expected.Except(states));
        Assert.DoesNotContain("unpowered", states);
    }

    [Fact]
    public void WithoutPowerNoBeltRuns()
    {
        var states = Conveyors(Create(VisualReferenceSceneKind.ConveyorUnpowered)).Select(feature => feature.State).ToHashSet();
        Assert.Contains("unpowered", states);
        Assert.DoesNotContain("flowing", states);
        Assert.DoesNotContain("congested", states);
    }

    [Fact]
    public void ABrownoutSlowsTheBeltsInsteadOfStoppingThem()
    {
        VisualReferenceScene weak = Create(VisualReferenceSceneKind.ConveyorBrownout);
        Assert.DoesNotContain(Conveyors(weak), feature => feature.State == "unpowered");
        double normal = Fastest(Create(VisualReferenceSceneKind.ConveyorStates)), slowed = Fastest(weak);
        Assert.InRange(slowed, normal * .4, normal * .6);

        static double Fastest(VisualReferenceScene scene) =>
            scene.Snapshot.Conveyors!.Pieces.Max(piece => piece.Flow?.OutputPerSecond ?? 0);
    }

    [Theory]
    [InlineData(VisualReferenceSceneKind.ConveyorPreviewRoad, PlacementContextState.Valid)]
    [InlineData(VisualReferenceSceneKind.ConveyorPreviewSlope, PlacementContextState.Invalid)]
    [InlineData(VisualReferenceSceneKind.ConveyorPreviewOccupied, PlacementContextState.Invalid)]
    public void PreviewsShowTheAnswerOfTheRunningMatch(VisualReferenceSceneKind kind, PlacementContextState expected)
    {
        VisualReferenceScene scene = Create(kind);
        ReferenceOverlay overlay = Assert.IsType<ReferenceOverlay>(scene.Overlay);
        Assert.True(expected == overlay.Placement.State, overlay.Placement.ToString());
        Assert.Equal(scene.Snapshot.Tick, overlay.Placement.Tick);
        Assert.False(overlay.Draw.Lines.IsEmpty);
        // The preview is lines only: nothing was built and nothing was paid.
        if (kind == VisualReferenceSceneKind.ConveyorPreviewSlope) Assert.Empty(Conveyors(scene));
    }

    [Fact]
    public void TheConveyorOverlayMarksTheBelts()
    {
        VisualReferenceScene scene = Create(VisualReferenceSceneKind.ConveyorOverlay);
        ReferenceOverlay overlay = Assert.IsType<ReferenceOverlay>(scene.Overlay);
        Assert.Equal(StrategicOverlayMode.Conveyors, overlay.Mode);
        Assert.True(RtsStrategicOverlayHudModel.IsCurrent(scene.Snapshot, overlay.Mode));
    }

    [Fact]
    public void AForeignBeltShowsOnlyWhereThePlayerCanSee()
    {
        using var yard = new ConveyorReferenceScene.Session(assets: null);
        // An own scout watches one place; the other lies far away from every own sensor.
        Vector3 near = ConveyorReferenceScene.Yard, far = new(1536, 0, 700);
        UnitDefinition scout = yard.Match.Services.UnitDefinitions[UnitIds.ScoutVehicle];
        yard.Match.UnitFactory.Create(scout, yard.Ground(near) + Vector3.UnitY * scout.Movement.HeightOffset, new PlayerId(1));
        EntityId seen = Foreign(near + Vector3.UnitX * 24), hidden = Foreign(far);
        EntityId own = yard.Place(ConveyorModule.Standard, near - Vector3.UnitX * 24);
        yard.Run(5);
        var shown = yard.Capture().Instances.ToArray().Select(instance => instance.Entity).ToHashSet();
        Assert.Contains(own, shown);
        Assert.Contains(seen, shown);
        Assert.DoesNotContain(hidden, shown);
        // Neither is listed among the own conveyors.
        Assert.DoesNotContain(yard.Capture().Conveyors!.Pieces, piece => piece.Entity == seen || piece.Entity == hidden);

        EntityId Foreign(Vector3 position)
        {
            var placement = new ConveyorPlacement(ConveyorModule.Standard, yard.Ground(position), BuildingOrientation.North, 0);
            EntityRegistry entities = yard.Match.Simulation.Entities;
            EntityId entity = entities.CreateEntity();
            var transform = new WorldTransform(placement.Bounds.Center, placement.Rotation, new Vector3(18) * placement.LocalScale);
            var presence = new SpatialPresence((placement.Bounds.Maximum - placement.Bounds.Minimum) / 2,
                new SpatialEntryMetadata(2, (ulong)ControllableEntityCategory.Logistics, SpatialMobility.Static));
            entities.AddComponent(entity, transform);
            entities.AddComponent(entity, presence);
            entities.AddComponent(entity, new ControllableEntity(new PlayerId(2), ControllableEntityCategory.Logistics));
            entities.AddComponent(entity, new VisualIdentity(1));
            entities.AddComponent(entity, new ConveyorPiece(new PlayerId(2), placement, ConveyorGeometry.Cost(placement)));
            entities.AddComponent(entity, new IntelligenceSignature(new FactionId(2), 0x9000_0000u | (uint)ConveyorModule.Standard));
            // Sensors look for targets in the spatial index, as in a match.
            yard.Match.Services.SpatialIndex.Upsert(presence.CreateEntry(entity, transform));
            return entity;
        }
    }

    public static TheoryData<string> Vehicles => new("cargo", "supply", "tank");

    [Theory]
    [MemberData(nameof(Vehicles))]
    public void VehiclesDriveUnderTheRunningBeltWithoutTouchingIt(string vehicle)
    {
        UnitId unit = vehicle switch
        {
            "cargo" => UnitIds.CargoTruck, "supply" => UnitIds.SupplyTruck, _ => UnitIds.MainBattleTank
        };
        var drive = ConveyorReferenceScene.DriveUnder(unit, assets: null);
        Vector3 size = DirectorateContent.CreateUnitCatalog()[unit].VisualScale;

        // It follows the road from one side of the belt to the other in one continuous drive.
        Vector3 belt = ConveyorReferenceScene.TrafficTarget;
        Assert.True(drive.Trace[0].Position.X < belt.X - 30);
        Assert.True(drive.Trace[^1].Position.X > belt.X + 30);
        Assert.All(drive.Trace.Zip(drive.Trace.Skip(1)), step =>
            Assert.InRange(Vector3.Distance(step.First.Position, step.Second.Position), 0, 1.5f));
        WorldTransform under = drive.Trace.MinBy(pose => MathF.Abs(pose.Position.X - belt.X));
        Assert.InRange(under.Position.Z, belt.Z - 6, belt.Z + 6);

        // Neither the belt above nor a foot beside it comes into contact with the vehicle body.
        Assert.All(drive.Trace, pose =>
        {
            float reach = MathF.Max(size.X, size.Z) * .5f;
            var body = new AxisAlignedBounds(pose.Position - new Vector3(size.Z * .5f, size.Y * .5f, size.X * .5f),
                pose.Position + new Vector3(size.Z * .5f, size.Y * .5f, size.X * .5f));
            foreach (ConveyorOwnedPiece piece in drive.Pieces)
            {
                AxisAlignedBounds bounds = piece.Piece.Placement.Bounds;
                Vector2 offset = new(pose.Position.X - bounds.Center.X, pose.Position.Z - bounds.Center.Z);
                if (offset.Length() > reach + 6) continue;
                if (piece.Piece.Placement.IsSupport)
                    Assert.True(MathF.Abs(offset.X) > size.Z * .5f || MathF.Abs(offset.Y) > size.X * .5f,
                        $"{vehicle} touches a foot at {pose.Position}.");
                else
                    Assert.True(bounds.Minimum.Y > body.Maximum.Y, $"{vehicle} touches the belt at {pose.Position}.");
            }
        });
    }

    [Theory]
    [InlineData(false, -14)]
    [InlineData(true, -14)]
    [InlineData(false, -40)]
    [InlineData(true, -40)]
    public void NoVehicleGetsStuckWhenAFootStandsInItsWay(bool tank, float start)
    {
        // The start and the target lie exactly in line with a foot, 8 m beside the road.
        Vector3 end = new(14, 0, 8);
        var drive = ConveyorReferenceScene.DriveUnder(tank ? UnitIds.MainBattleTank : UnitIds.CargoTruck, assets: null,
            new(start, 0, 8), end);
        Vector3 left = drive.Trace[^1].Position - ConveyorReferenceScene.TrafficTarget - end;
        Assert.True(new Vector2(left.X, left.Z).Length() < 4, $"Stopped at {drive.Trace[^1].Position}.");
    }

    private static VisualReferenceScene Create(VisualReferenceSceneKind kind) =>
        VisualReferenceScene.Create(kind, CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create()));

    private static ConveyorFeaturePresentationMetadata[] Conveyors(VisualReferenceScene scene) =>
        scene.Snapshot.Instances.ToArray().Where(instance => instance.ConveyorFeature.IsSpecified)
            .Select(instance => instance.ConveyorFeature).ToArray();
}
