using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

[Collection("Native scene output")]
public sealed class TacticalArtworkTests
{
    [Fact]
    public void OrderArtworkCopiesExistingIntentAndExpiryWithoutInventingAnAcknowledgement()
    {
        var feedback=new RtsCommandFeedback();
        feedback.Show(new(12,0,34),true,true,attackMove:true);
        var copy=feedback.View;
        Assert.Equal(RtsCommandMarkerKind.AttackMove,copy.Kind);
        Assert.True(copy.Valid); Assert.True(copy.Visible);
        feedback.Advance(TimeSpan.FromSeconds(.79)); Assert.True(feedback.View.Visible);
        feedback.Advance(TimeSpan.FromSeconds(.02)); Assert.False(feedback.View.Visible);
        Assert.True(copy.Visible); // Published value cannot be changed by the controller.
        feedback.Show(Vector3.Zero,false); Assert.False(feedback.View.Valid);
        Assert.Equal(RtsCommandMarkerKind.Move,feedback.View.Kind);
        feedback.Clear(); Assert.False(feedback.View.Visible);
    }
    [Theory]
    [InlineData(1280,720,96u,.75f)] [InlineData(1920,1080,144u,1f)]
    [InlineData(2560,1440,192u,2f)] [InlineData(3440,1440,144u,1f)] [InlineData(3840,2160,192u,1f)]
    public void CameraFootprintUsesExistingFittedMapAndStaysInsideItsHitBounds(int width,int height,uint dpi,float scale)
    {
        var layout=GameplayHudLayout.Create(width,height,dpi,scale);
        var rect=RtsMinimapInteractionLayout.GetMapRect(layout);
        var bounds=new AxisAlignedBounds(new(-500,0,-1000),new(500,20,1000));
        Span<Vector2> points=stackalloc Vector2[RtsMinimapCameraFootprint.MaximumCorners];
        foreach (float yaw in new[]{0f,MathF.PI/4,MathF.PI/2})
        {
            var camera=new RtsCamera(new RtsCameraSettings{InitialYawRadians=yaw});
            int count=RtsMinimapCameraFootprint.Project(camera,rect,bounds,width,height,points);
            Assert.InRange(count,3,8);
            for(int i=0;i<count;i++) Assert.True(rect.Contains(points[i]));
            Assert.True(Vector2.DistanceSquared(points[0],points[1])>1);
            Assert.True(Vector2.DistanceSquared(points[0],points[count-1])>1);
        }
    }
    [Theory]
    [InlineData(0f)] [InlineData(45f)] [InlineData(130f)]
    public void CameraFootprintCoversTheWholeMapInTheOverview(float yaw)
    {
        var bounds=new AxisAlignedBounds(Vector3.Zero,new(3072,60,3072));
        var camera=new RtsCamera(RtsVisualReference.CreateCameraSettings(new(400,0,1500)).WithOverviewOf(bounds) with {InitialYawRadians=yaw*MathF.PI/180});
        camera.ApplyState(camera.CaptureState() with {Distance=camera.Settings.MaximumDistance});
        Span<Vector2> points=stackalloc Vector2[RtsMinimapCameraFootprint.MaximumCorners];
        int count=RtsMinimapCameraFootprint.Project(camera,new(100,200,300,200),bounds,1920,1080,points);
        float area=0;
        for(int i=0;i<count;i++) { var a=points[i]; var b=points[(i+1)%count]; area+=a.X*b.Y-a.Y*b.X; }
        Assert.Equal(300*200,MathF.Abs(area)/2,300f);
    }
    [Fact]
    public void NativeWorldStatusRequiresCurrentOwnedSingleEntityFactsAndNeverAnAggregateOrForeignDetails()
    {
        string root=AppContext.BaseDirectory;
        while(!File.Exists(Path.Combine(root,"ForgeLine.sln")))root=Directory.GetParent(root)!.FullName;
        using var platform=new WindowsPlatform();
        using IWindow window=platform.CreateWindow(new("FORGELINE tactical privacy",1280,720));
        using var device=GraphicsDeviceFactory.CreateForWindow(window,new(){ForceSoftwareAdapter=true,EnableVSync=false});
        using var renderer=new RtsInformationOverlayRenderer(device,RuntimeAssetCatalog.Load(Path.Combine(root,"assets/runtime")));
        EntityId entity=new(1,1);
        var instance=new RenderInstance(entity,new(Vector3.Zero,Quaternion.Identity,new(12,6,40)),new(1),RenderMaterialHandle.Default,
            RenderVisibilityMask.World,Selectable:new(new PlayerId(1),ControllableEntityCategory.Unit));
        var selection=PlayerSelectionSummary.Empty with {Count=1,PrimaryEntity=entity,Kind=PlayerSelectionKind.Unit,
            HasHealth=true,HealthFraction=.2,HasSupply=true,FuelFraction=.3,AmmunitionFraction=.5};
        var experience=default(PlayerExperienceSnapshot) with {Player=new(1),Tick=new(1),Selection=selection};
        var view=RtsInformationLayerView.Empty with {MinimapEnabled=false,SelectedEntities=[entity]};
        var camera=new RtsCamera();
        Render(instance,experience);
        Assert.Equal(4,renderer.LastWorldCorners); Assert.Equal(3,renderer.LastWorldMeters);
        Render(instance,experience with {Selection=selection with {Count=2}});
        Assert.Equal(4,renderer.LastWorldCorners); Assert.Equal(0,renderer.LastWorldMeters);
        Render(instance,experience with {Selection=selection with {HasHealth=false,HasSupply=false}});
        Assert.Equal(0,renderer.LastWorldMeters);
        Render(instance,experience with {Selection=selection with {HealthFraction=double.NaN,FuelFraction=double.PositiveInfinity}});
        Assert.Equal(0,renderer.LastWorldMeters);
        Render(instance,experience with {Tick=new(0)});
        Assert.Equal(0,renderer.LastWorldCorners); Assert.Equal(0,renderer.LastWorldMeters);
        Render(instance with {Visibility=RenderVisibilityMask.None},experience);
        Assert.Equal(0,renderer.LastWorldCorners); Assert.Equal(0,renderer.LastWorldMeters);
        Render(instance with {Selectable=new(new PlayerId(2),ControllableEntityCategory.Unit)},experience);
        Assert.Equal(0,renderer.LastWorldCorners); Assert.Equal(0,renderer.LastWorldMeters);
        // Repeated thousand-unit map/group updates reuse atlas pages and bounded buffers.
        var army = Enumerable.Range(1,1000).Select(i => instance with { Entity=new EntityId((uint)i,1),UnitFeature=new(UnitIds.MainBattleTank,default),
            Transform=instance.Transform with {Position=new Vector3((i%40-20)*8,0,(i/40-12)*8)} }).ToArray();
        var armyView=view with {MinimapEnabled=true,SelectedEntities=army.Select(i=>i.Entity).ToArray()};
        var armySnapshot=new PresentationSnapshot(new SimulationTick(1),TimeSpan.FromMilliseconds(50),1000,army,
            playerExperience:experience with {Selection=selection with {Count=1000}});
        var model = new RtsMinimapScratch().Update(armySnapshot,new(new(-500),new(500)),new PlayerId(1),armyView.SelectedEntities,Array.Empty<EntityId>());
        Assert.Equal(2000,model.Symbols.Count); // Unit glyph plus selected-group glyph per unit.
        long uploads=device.Diagnostics.Resources.TextureUploadCount;
        int buffers=renderer.SkinDiagnostics.Buffers;
        for(int frame=0;frame<12;frame++)
        {
            device.RenderFrame(GraphicsColor.ForgeLineClear,c=>renderer.Render(c,camera,armySnapshot,new(new(-500),new(500)),armyView,CombatGroupOverviewView.Empty,96));
            Assert.Equal(0,renderer.SkinDiagnostics.DroppedQuads);
            Assert.Equal(0,renderer.LastWorldMeters);
            Assert.True(renderer.SkinDiagnostics.Vertices >= 12_000);
            Assert.Equal(buffers,renderer.SkinDiagnostics.Buffers);
            Assert.Equal(uploads,device.Diagnostics.Resources.TextureUploadCount);
        }
        void Render(RenderInstance item,PlayerExperienceSnapshot facts)
        {
            var snapshot=new PresentationSnapshot(new SimulationTick(1),TimeSpan.FromMilliseconds(50),1,[item],playerExperience:facts);
            device.RenderFrame(GraphicsColor.ForgeLineClear,c=>renderer.Render(c,camera,snapshot,new(new(-500),new(500)),view,CombatGroupOverviewView.Empty,96));
            Assert.Equal(0,renderer.SkinDiagnostics.DroppedQuads); Assert.Equal(0,renderer.SkinDiagnostics.MissingAssets);
        }
    }
}
