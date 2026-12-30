using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class ReconDroneReferenceSceneTests
{
    [Fact]
    public void TheDroneWatchesABatteryAndTheOtherOneTrailsSmoke()
    {
        TerrainWorld terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        VisualReferenceScene scene = VisualReferenceScene.Create(VisualReferenceSceneKind.ReconDrone, terrain);
        RenderInstance[] drones = [.. scene.Snapshot.Instances.ToArray().Where(static instance => instance.UnitFeature.Unit == UnitIds.ReconDrone)];
        Assert.Equal(2, drones.Length);
        Assert.All(drones, static drone => Assert.True(drone.UnitFeature.IsAirborne && drone.Transform.Position.Y > 40));
        Assert.Equal(2, scene.Snapshot.Instances.ToArray().Count(static instance => instance.UnitFeature.Unit == UnitIds.MobileArtillery));
        Assert.Contains(scene.Snapshot.Marks.Targets, mark => Vector3.Distance(mark.Position, scene.Target) < 60);
        Assert.Contains(scene.Snapshot.Instances.ToArray(), static instance => instance.VfxFeature.Kind == VfxEffectKind.PersistentLightSmoke && instance.VfxFeature.SourceVelocity.Length() > 8);
        Assert.NotEmpty(scene.Overlay!.Draw.Lines.ToArray());
        Assert.Equal(scene.Fingerprint, VisualReferenceScene.Create(VisualReferenceSceneKind.ReconDrone, terrain).Fingerprint);
    }
}
