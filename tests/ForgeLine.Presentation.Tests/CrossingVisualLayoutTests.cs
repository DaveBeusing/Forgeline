using System.Numerics;
using System.Text.Json;
using ForgeLine.Game;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class CrossingVisualLayoutTests
{
    [Theory]
    [InlineData("crossing.north_bridge",18)]
    [InlineData("crossing.south_ford",12)]
    public void MeshForwardFollowsTheExistingEdgeWithoutEditingTheMap(string key,float width)
    {
        var map=CentralDivideBattlefield.Create();
        var terrain=CentralDivideTerrainFactory.Create(map);
        var options=new JsonSerializerOptions { IncludeFields=true };
        string before=JsonSerializer.Serialize(new { map.RoadNodes,map.RoadEdges,map.Crossings,map.WorldObjects },options);
        var layout=CrossingVisualLayout.Create(map,terrain);
        var crossing=map.Crossings.Single(x=>x.Key==key);
        var edge=map.RoadEdges.Single(x=>x.Key==crossing.LogisticsEdgeKey);
        Vector3 a=map.RoadNodes.Single(x=>x.Key==edge.SourceNodeKey).Position;
        Vector3 b=map.RoadNodes.Single(x=>x.Key==edge.DestinationNodeKey).Position;
        Vector3 forward=Vector3.Transform(Vector3.UnitZ,layout.Crossings[key].Rotation);
        forward=Vector3.Normalize(new(forward.X,0,forward.Z));
        Assert.True(Vector3.Dot(forward,Vector3.Normalize(b-a))>.99999f);
        Assert.Equal(width,layout.Crossings[key].Scale.X);
        Assert.Equal(before,JsonSerializer.Serialize(new { map.RoadNodes,map.RoadEdges,map.Crossings,map.WorldObjects },options));
    }

    [Fact]
    public void SourceApronTopsMeetTheActualDeckEndsAndRoadAtMillimetreTolerance()
    {
        var map=CentralDivideBattlefield.Create();var terrain=CentralDivideTerrainFactory.Create(map);
        var layout=CrossingVisualLayout.Create(map,terrain);
        var feature=new InfrastructureFeaturePresentationMetadata(InfrastructurePresentationKind.RoadBridge,InfrastructurePresentationState.Operational);
        Matrix4x4 bridge=InfrastructurePresentationCatalog.AdjustWorldTransform(feature,layout.Crossings["crossing.north_bridge"].ToMatrix());
        Vector3 near=Vector3.Transform(new(0,-.07f,-.5f),bridge),far=Vector3.Transform(new(0,-.07f,.5f),bridge);
        Check("kit.bridge-apron.north",near,1507);
        Check("kit.bridge-apron.south",far,1565);
        void Check(string key,Vector3 expectedHigh,float outsideX)
        {
            var world=layout.Aprons[key].ToMatrix();
            Vector3 high=Vector3.Transform(new(0,.23f,-.5f),world);
            Vector3 low=Vector3.Transform(new(0,-.35f,.5f),world);
            Assert.InRange(Vector3.Distance(high,expectedHigh),0,.001f);
            Assert.InRange(MathF.Abs(low.X-outsideX),0,.001f);
            Assert.InRange(MathF.Abs(low.Z-920),0,.001f);
            Assert.True(terrain.TrySampleHeight(outsideX,920,out float height));
            Assert.True(low.Y>=height+.029f);
            var roadEnds=layout.Approaches.Where(x=>x.InfrastructureFeature.Kind==InfrastructurePresentationKind.RoadSegment)
                .SelectMany(x=>new[] { RoadPoint(x,0,-.5f),RoadPoint(x,0,.5f) })
                .Where(x=>MathF.Abs(x.X-outsideX)<.001f&&MathF.Abs(x.Z-920)<.001f).ToArray();
            Assert.InRange(Vector3.Distance(low,Assert.Single(roadEnds)),0,.001f);
        }
    }

    [Fact]
    public void ApproachesKeepTheTwelveMetreLaneAndPairedTwoPointFourMetreShoulders()
    {
        var map=CentralDivideBattlefield.Create();var layout=CrossingVisualLayout.Create(map,CentralDivideTerrainFactory.Create(map));
        // Another road cuts three of the 156 shoulders in two.
        Assert.Equal(237,layout.Approaches.Count);
        Assert.Equal(78,layout.Approaches.Count(x=>x.InfrastructureFeature.Kind==InfrastructurePresentationKind.RoadSegment));
        Assert.Equal(159,layout.Approaches.Count(x=>x.InfrastructureFeature.Kind==InfrastructurePresentationKind.RoadShoulder));
        Assert.Equal(237,layout.Approaches.Select(x=>x.Entity).Distinct().Count());
        Assert.All(layout.Approaches,x=>
        {
            Assert.False(x.Selectable.IsSelectable);
            float width=x.InfrastructureFeature.Kind==InfrastructurePresentationKind.RoadShoulder?x.Transform.Scale.X*.16f:x.Transform.Scale.X;
            Assert.Equal(x.InfrastructureFeature.Kind==InfrastructurePresentationKind.RoadShoulder?2.4f:12,width,4);
        });
    }

    [Theory]
    [InlineData(920)]
    [InlineData(2200)]
    public void DrawnTruckContactMatchesTheSurfaceWhileItsHorizontalPoseAndScaleStayFixed(float z)
    {
        var map=CentralDivideBattlefield.Create();var terrain=CentralDivideTerrainFactory.Create(map);
        var layout=CrossingVisualLayout.Create(map,terrain);
        var units=DirectorateContent.CreateUnitCatalog();
        foreach(float x in new float[] { 1380,1486,1500,1511,1520,1536,1552,1561,1575,1586,1692 })
        foreach(bool cargo in new bool[] { true,false })
        {
            var definition=units[cargo?UnitIds.CargoTruck:UnitIds.SupplyTruck];
            Assert.True(terrain.TrySampleHeight(x,z,out float ground));
            var original=new RenderTransform(new(x,ground+definition.Movement.HeightOffset,z),Quaternion.CreateFromAxisAngle(Vector3.UnitY,MathF.PI/2),definition.VisualScale);
            var drawn=layout.GroundTruck(original,cargo,true,true);
            Assert.Equal(original.Position.X,drawn.Position.X);Assert.Equal(original.Position.Z,drawn.Position.Z);
            Assert.Equal(original.Scale,drawn.Scale);
            Vector3 up=Vector3.Transform(Vector3.UnitY,drawn.Rotation);
            Vector3 contact=drawn.Position-up*definition.Movement.HeightOffset;
            Assert.True(layout.TryDrivingSurface(contact,out float floor,out _));
            Assert.InRange(MathF.Abs(contact.Y-floor),0,.001f);
            Assert.Equal(original,layout.GroundTruck(original,cargo,false,false));
        }
    }

    [Fact]
    public void EveryApproachAndShoulderClearsTerrainAcrossItsWidthWithSolidGroundedSupport()
    {
        var map=CentralDivideBattlefield.Create();var terrain=CentralDivideTerrainFactory.Create(map);
        var layout=CrossingVisualLayout.Create(map,terrain);
        foreach(var item in layout.Approaches)
        {
            bool shoulder=item.InfrastructureFeature.Kind==InfrastructurePresentationKind.RoadShoulder;
            var world=InfrastructurePresentationCatalog.AdjustWorldTransform(item.InfrastructureFeature,item.Transform.ToMatrix());
            for(int i=0;i<=16;i++)
            for(int lateral=-6;lateral<=6;lateral++)
            {
                float x=lateral*(shoulder?.08f:.5f)/6,z=i/16f-.5f;
                Vector3 top=Vector3.Transform(new(x,shoulder?-.43f:-.42f,z),world);
                Vector3 bottom=Vector3.Transform(new(x,shoulder?-.49f:-.5f,z),world);
                Assert.True(terrain.TrySampleHeight(top.X,top.Z,out float ground));
                Assert.True(top.Y>=ground+(shoulder?.025f:.028f),$"Road surface intersects terrain at {top}.");
                Assert.True(terrain.TrySampleHeight(bottom.X,bottom.Z,out float under));
                Assert.True(bottom.Y<=under+.001f,$"Support floats above terrain at {bottom}.");
            }
        }
    }

    [Fact]
    public void RoadsFollowTheGroundFromNodeToNodeWithoutSinkingOrFloating()
    {
        var map=CentralDivideBattlefield.Create();var terrain=CentralDivideTerrainFactory.Create(map);
        var layout=CrossingVisualLayout.Create(map,terrain);
        var edges=map.RoadEdges.Where(e=>map.Crossings.All(c=>c.LogisticsEdgeKey!=e.Key)).ToArray();
        Assert.Equal(6,edges.Length);
        Assert.All(edges,edge=>Assert.True(layout.IsReplacedRoad(edge.Key)&&layout.IsReplacedRoad(edge.Key+".shoulder.left")));
        Assert.All(map.Crossings,crossing=>Assert.False(layout.IsReplacedRoad(crossing.LogisticsEdgeKey)));
        Assert.InRange(layout.Roads.Count,18,1500);
        Assert.Equal(layout.Roads.Count,layout.Roads.Select(x=>x.Entity).Distinct().Count());
        Assert.Empty(layout.Roads.Select(x=>x.Entity).Intersect(layout.Approaches.Select(x=>x.Entity)));
        var surfaces=layout.Roads.Concat(layout.Approaches).Select(x=>
        {
            bool shoulder=x.InfrastructureFeature.Kind==InfrastructurePresentationKind.RoadShoulder;
            var world=InfrastructurePresentationCatalog.AdjustWorldTransform(x.InfrastructureFeature,x.Transform.ToMatrix());
            Assert.True(Matrix4x4.Invert(world,out var inverse));
            return (Inverse:inverse,HalfWidth:shoulder?.08f:.5f,Top:shoulder?-.43f:-.42f);
        }).ToArray();
        // Where roads meet, the ground may hide the part of a shoulder that lies below another surface. That one is clear of the ground.
        bool Hidden(Vector3 point,float ground)=>surfaces.Any(x=>Vector3.Transform(point with { Y=ground+.02f },x.Inverse) is var p&&
            MathF.Abs(p.X)<=x.HalfWidth&&MathF.Abs(p.Z)<=.5f&&p.Y<=x.Top);
        foreach(var item in layout.Roads)
        {
            bool shoulder=item.InfrastructureFeature.Kind==InfrastructurePresentationKind.RoadShoulder;
            var world=InfrastructurePresentationCatalog.AdjustWorldTransform(item.InfrastructureFeature,item.Transform.ToMatrix());
            for(int i=0;i<=32;i++)
            for(int lateral=-6;lateral<=6;lateral+=2)
            {
                float x=lateral*(shoulder?.08f:.5f)/6,z=i/32f-.5f;
                Vector3 top=Vector3.Transform(new(x,shoulder?-.43f:-.42f,z),world);
                Vector3 bottom=Vector3.Transform(new(x,shoulder?-.49f:-.5f,z),world);
                Assert.True(terrain.TrySampleHeight(top.X,top.Z,out float ground));
                Assert.True(top.Y>=ground+.02f||shoulder&&Hidden(top,ground),$"Road surface intersects terrain at {top}: {top.Y-ground}.");
                Assert.True(terrain.TrySampleHeight(bottom.X,bottom.Z,out float under));
                Assert.True(bottom.Y<=under+.02f,$"Support floats above terrain at {bottom}: {bottom.Y-under}.");
            }
        }
        // The straight roads that meet at a node replace its separate junction piece.
        Assert.All(map.RoadNodes,node=>Assert.True(layout.IsReplacedRoad(node.Key+".surface")));
        foreach(var edge in edges)
        {
            Vector3 from=map.RoadNodes.Single(n=>n.Key==edge.SourceNodeKey).Position,to=map.RoadNodes.Single(n=>n.Key==edge.DestinationNodeKey).Position;
            for(int i=1;i<200;i++)
            {
                Vector3 point=Vector3.Lerp(from,to,i/200f);
                Assert.True(layout.TryDrivingSurface(point,out float height,out _),$"{edge.Key} has a hole at {point}.");
                Assert.True(terrain.TrySampleHeight(point.X,point.Z,out float ground));
                Assert.InRange(height-ground,.02f,1.5f);
            }
        }
    }

    [Fact]
    public void NeighbouringRoadPiecesOverlapSoThatNoGapShows()
    {
        var map=CentralDivideBattlefield.Create();
        var layout=CrossingVisualLayout.Create(map,CentralDivideTerrainFactory.Create(map));
        int joints=0,shoulders=0;
        RenderInstance[] roads=[..layout.Roads.Where(x=>x.InfrastructureFeature.Kind==InfrastructurePresentationKind.RoadSegment)];
        for(int i=0;i<roads.Length;i++)
        {
            // The shoulders of a road follow it in the list. Another road may cover a part of them.
            int first=layout.Roads.IndexOf(roads[i])+1,last=i+1<roads.Length?layout.Roads.IndexOf(roads[i+1]):layout.Roads.Count;
            for(int k=first;k<last;k++)
            {
                if(MathF.Abs(Quaternion.Dot(roads[i].Transform.Rotation,layout.Roads[k].Transform.Rotation))<.99999f)continue;
                // Beside another road, a strip of the shoulder remains on its outer side.
                if(layout.Roads[k].Transform.Scale.X<14.99f)continue;
                shoulders++;
                Assert.InRange(Reach(roads[i],.5f)+Reach(layout.Roads[k],.08f)-Across(roads[i],layout.Roads[k]),.02f,.1f);
            }
            if(i+1==roads.Length)break;
            Vector3 end=Top(roads[i],.5f),start=Top(roads[i+1],-.5f);
            if(Vector3.Distance(end,start)>1)continue;
            joints++;
            Assert.InRange(Vector3.Dot(end-start,Vector3.Transform(Vector3.UnitZ,roads[i].Transform.Rotation)),.02f,.1f);
        }
        Assert.InRange(shoulders,roads.Length,roads.Length*4);
        Assert.InRange(joints,10,500);

        static Vector3 Top(RenderInstance piece,float z)=>Vector3.Transform(new(0,-.42f,z),
            InfrastructurePresentationCatalog.AdjustWorldTransform(piece.InfrastructureFeature,piece.Transform.ToMatrix()));
        static float Reach(RenderInstance piece,float half)=>piece.Transform.Scale.X*half;
        static float Across(RenderInstance a,RenderInstance b)=>
            MathF.Abs(Vector3.Dot(b.Transform.Position-a.Transform.Position,Vector3.Transform(Vector3.UnitX,a.Transform.Rotation)));
    }

    [Theory]
    [InlineData("decal.crack.north",WorldVisualId.DecalConcreteCrack,18f,.004f)]
    [InlineData("decal.roadwear.center",WorldVisualId.DecalRoadWear,42f,-.01f)]
    public void AuthoredBridgeOverlaysFollowTheDeckWithoutChangingTheMapOrLeakingPastTheRails(string key,WorldVisualId visual,float length,float lift)
    {
        var map=CentralDivideBattlefield.Create();var terrain=CentralDivideTerrainFactory.Create(map);
        var layout=CrossingVisualLayout.Create(map,terrain);
        var item=map.WorldObjects.Single(x=>x.Key==key);
        Assert.True(terrain.TrySampleHeight(item.Position.X,item.Position.Z,out float ground));
        var original=new RenderTransform(item.Position with { Y=ground+.04f },
            Quaternion.CreateFromAxisAngle(Vector3.UnitY,item.RotationDegrees*MathF.PI/180),item.Scale);
        var drawn=layout.AlignBridgeOverlay(original,visual);
        Assert.Equal(visual==WorldVisualId.DecalRoadWear,layout.IsCoveredGroundWear(original,visual,true));
        Assert.False(layout.IsCoveredGroundWear(original,visual,false));
        Assert.Equal(original.Scale with { X=length },drawn.Scale);
        Assert.NotEqual(original,drawn);
        var unrelated=original with { Position=original.Position+Vector3.UnitX };
        Assert.Equal(unrelated,layout.AlignBridgeOverlay(unrelated,visual));
        var destroyed=layout.AlignBridgeOverlay(original,visual,false);
        Assert.True(terrain.TrySampleHeight(destroyed.Position.X,destroyed.Position.Z,out float destroyedGround));
        Assert.Equal(destroyedGround+.04f,destroyed.Position.Y,4);
        var feature=new InfrastructureFeaturePresentationMetadata(InfrastructurePresentationKind.RoadBridge,InfrastructurePresentationState.Operational);
        var bridge=InfrastructurePresentationCatalog.AdjustWorldTransform(feature,layout.Crossings["crossing.north_bridge"].ToMatrix());
        Assert.True(Matrix4x4.Invert(bridge,out var inverse));
        for(int x=-1;x<=1;x+=2)
        for(int z=-1;z<=1;z+=2)
        {
            Vector3 corner=Vector3.Transform(new(x*.5f,0,z*.5f),drawn.ToMatrix());
            Vector3 local=Vector3.Transform(corner,inverse);
            Assert.InRange(MathF.Abs(local.X),0,.46f);
            Assert.InRange(MathF.Abs(local.Z),0,.5f);
            // The worn14m strip includes deck margins beyond the unchanged12m driving lane.
            Assert.InRange(MathF.Abs((local.Y+.07f)*layout.Crossings["crossing.north_bridge"].Scale.Y-lift),0,.0002f);
            Vector3 normal=Vector3.Transform(Vector3.UnitY,layout.Crossings["crossing.north_bridge"].Rotation);
            Assert.True(Vector3.Dot(Vector3.Transform(Vector3.UnitY,drawn.Rotation),normal)>.99999f);
        }
        Assert.Equal(visual==WorldVisualId.DecalConcreteCrack?new Vector3(1535,0,918):new Vector3(1536,0,920),item.Position);
        Assert.Equal(visual==WorldVisualId.DecalConcreteCrack?18:72,item.Scale.X);
        Assert.Equal(90,item.RotationDegrees);
    }

    private static Vector3 RoadPoint(RenderInstance item,float x,float z)=>Vector3.Transform(new(x,-.42f,z),
        InfrastructurePresentationCatalog.AdjustWorldTransform(item.InfrastructureFeature,item.Transform.ToMatrix()));

    [Theory]
    [InlineData(920)]
    [InlineData(2200)]
    public void TheDrivingPlaneClearsCanonicalTerrainAcrossTheLane(float z)
    {
        var map=CentralDivideBattlefield.Create();var terrain=CentralDivideTerrainFactory.Create(map);
        var layout=CrossingVisualLayout.Create(map,terrain);
        for(int i=-21;i<=21;i++)
        foreach(float side in new float[] { -6,0,6 })
        {
            Vector3 point=new(1536+i,0,z+side);
            Assert.True(layout.TryDrivingSurface(point,out float floor,out _));
            Assert.True(terrain.TrySampleHeight(point.X,point.Z,out float ground));
            Assert.True(floor>=ground-.001f);
        }
    }
}
