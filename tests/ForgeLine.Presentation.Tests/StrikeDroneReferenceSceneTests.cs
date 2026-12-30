using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class StrikeDroneReferenceSceneTests
{
    [Fact]
    public void AnOwnDroneDivesWhileTheTeamKneelsAndTheTruckIsWarned()
    {
        TerrainWorld terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        VisualReferenceScene scene = VisualReferenceScene.Create(VisualReferenceSceneKind.StrikeDrone, terrain);
        StrikeView own = Assert.Single(scene.Snapshot.Strikes.Strikes, static strike => strike.Own && strike.Diving);
        Assert.InRange(own.Place!.Value.Y - own.Aim.Y, 0, 20);
        Assert.Contains(scene.Snapshot.Strikes.Strikes, static strike => !strike.Own);
        RenderInstance[] all = scene.Snapshot.Instances.ToArray();
        Assert.Equal(3, all.Count(static instance => instance.UnitFeature.Unit == UnitIds.DroneTeam || instance.UnitFeature.Unit == UnitIds.MainBattleTank));
        Assert.True(Vector3.Distance(own.Aim, scene.Target) < 20);
        Vector4[] colors = [.. scene.Overlay!.Draw.Lines.ToArray().Select(static line => line.Color).Distinct()];
        Assert.Contains(StrikeSnapshot.OwnColor, colors);
        Assert.Contains(StrikeSnapshot.WarningColor, colors);
        Assert.Equal(scene.Fingerprint, VisualReferenceScene.Create(VisualReferenceSceneKind.StrikeDrone, terrain).Fingerprint);
    }
}
