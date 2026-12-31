using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

// Derived scenery over existing geography. No graph, blocker or ECS transform is changed.
internal sealed class CrossingVisualLayout
{
    private static readonly (float Cargo,float Supply) TruckOffsets=CreateTruckOffsets();
    private const float Clearance=.03f;
    private static readonly float[] CrossSamples=[-9,-8.4f,-6,0,6,8.4f,9];
    private readonly List<DrivingSurface> _surfaces=[];
    private readonly List<DrivingCorridor> _corridors=[];
    private readonly record struct DrivingSurface(Vector3 Center,Vector3 Direction,Vector3 Normal,float HalfLength,bool Bridge);
    private readonly record struct DrivingCorridor(Vector3 Center,Vector3 Direction,float HalfLength,bool Bridge);
    internal Dictionary<string,RenderTransform> Crossings { get; }=new(StringComparer.Ordinal);
    internal Dictionary<string,RenderTransform> Aprons { get; }=new(StringComparer.Ordinal);
    internal List<RenderInstance> Approaches { get; }=[];
    /// <summary>Roads without a crossing, in pieces that follow the ground.</summary>
    internal List<RenderInstance> Roads { get; }=[];
    // Pieces that end exactly on each other let their dark end faces shine through as single pixels.
    private const float PieceOverlap=.04f;
    // Half the road and half the shoulder, less the same overlap.
    private const float ShoulderOffset=7.2f-PieceOverlap;
    private const float RoadWidth=12,RoadStep=8,LongestRoadPiece=64,LargestRoadGap=.3f,RoadLevel=.02f,ShoulderDrop=.02f,JunctionReach=6;
    private readonly List<RoadSurface> _roads=[];
    private readonly Dictionary<string,RoadNode> _roadNodes=new(StringComparer.Ordinal);
    private readonly record struct RoadNode(Vector3 Top,Vector3 Normal,float Thickness);
    private readonly HashSet<string> _roadKeys=new(StringComparer.Ordinal);
    private readonly record struct RoadSurface(Vector3 Center,Vector3 Direction,float HalfLength,DrivingSurface[] Pieces);
    private readonly List<BridgeOverlay> _bridgeOverlays=[];
    private readonly record struct BridgeOverlay(WorldVisualId Visual,Vector2 Original,RenderTransform Deck,RenderTransform Ground);

    internal static CrossingVisualLayout Create(BattlefieldDefinition map,TerrainWorld terrain)
    {
        var result=new CrossingVisualLayout();
        if(RoadVisualNetwork.IsPlace(map))result.AddPlaceBridges(map,terrain);
        else foreach(var crossing in map.Crossings)
        {
            var edge=map.RoadEdges.Single(x=>x.Key==crossing.LogisticsEdgeKey);
            Vector3 start=map.RoadNodes.Single(x=>x.Key==edge.SourceNodeKey).Position;
            Vector3 end=map.RoadNodes.Single(x=>x.Key==edge.DestinationNodeKey).Position;
            Vector3 direction=Vector3.Normalize(new(end.X-start.X,0,end.Z-start.Z));
            Vector3 side=Vector3.Cross(Vector3.UnitY,direction);
            float yaw=MathF.Atan2(direction.X,direction.Z);
            bool bridge=crossing.LogisticsEdgeKey.Contains("bridge",StringComparison.OrdinalIgnoreCase);
            Vector3 center=Ground(crossing.Position);
            if(MathF.Abs(Vector3.Dot(center-start,side))>.001f)
                throw new InvalidOperationException("Crossing center is not on its authoritative road edge.");
            Vector3 near=Ground(center-direction*21),far=Ground(center+direction*21);
            Vector3 span=far-near;
            Quaternion rotation=Quaternion.CreateFromYawPitchRoll(yaw,-MathF.Atan2(span.Y,42),0);
            Vector3 normal=Vector3.Transform(Vector3.UnitY,rotation);
            Vector3 anchor=(near+far)*.5f;
            float crown=0;
            for(int i=0;i<=16;i++)
            foreach(float lateral in CrossSamples)
            {
                Vector3 p=Vector3.Lerp(near,far,i/16f)+side*lateral;
                crown=Math.Max(crown,Ground(p).Y-PlaneHeight(anchor,normal,p));
            }
            anchor.Y+=crown+Clearance;
            Vector3 nearTop=near with { Y=PlaneHeight(anchor,normal,near) };
            Vector3 farTop=far with { Y=PlaneHeight(anchor,normal,far) };
            Vector3[] nearPath=ClearPath(start,Ground(center-direction*29));
            Vector3[] farPath=ClearPath(Ground(center+direction*29),end);
            // Raising both ramp endpoints clears its interior without breaking a shared road edge.
            float nearLift=RequiredLift(nearPath[^1],nearTop),farLift=RequiredLift(farTop,farPath[0]);
            nearPath[^1]+=Vector3.UnitY*nearLift;nearTop+=Vector3.UnitY*nearLift;
            farPath[0]+=Vector3.UnitY*farLift;farTop+=Vector3.UnitY*farLift;
            span=farTop-nearTop;
            rotation=Pose(nearTop,farTop);
            normal=Vector3.Transform(Vector3.UnitY,rotation);
            anchor=(nearTop+farTop)*.5f;
            AddSurface(nearTop,farTop);
            result._corridors.Add(new(center,direction,Math.Max(MathF.Abs(Vector3.Dot(start-center,direction)),MathF.Abs(Vector3.Dot(end-center,direction))),bridge));
            // Catalog lift plus the authored top: bridge (.25-.07)*4; road (.48-.42)*.35.
            float floorOffset=bridge?.72f:.021f;
            result.Crossings.Add(crossing.Key,new(anchor-normal*floorOffset,rotation,
                new(bridge?18:12,bridge?4:.35f,span.Length())));
            // Only the first map has ramps of its own. Elsewhere the road leads up to the deck.
            if(crossing.Key=="crossing.north_bridge")
            {
                result.Aprons.Add("kit.bridge-apron.north",Apron(nearTop,nearPath[^1],-direction));
                result.Aprons.Add("kit.bridge-apron.south",Apron(farTop,farPath[0],direction));
                AddSurface(nearPath[^1],nearTop);AddSurface(farTop,farPath[0]);
            }
            else
            {
                AddStrip(nearPath[^1],nearTop);
                AddStrip(farTop,farPath[0]);
            }
            EmitPath(nearPath);EmitPath(farPath);
            if(bridge)
            foreach(var item in map.WorldObjects)
            {
                if(item.Key is not ("decal.crack.north" or "decal.roadwear.center"))continue;
                Vector3 offset=Vector3.Transform(new Vector3(item.Position.X-center.X,0,item.Position.Z-center.Z),rotation);
                Vector3 scale=item.Scale with { X=Math.Min(item.Scale.X,42) };
                float lift=item.Visual==WorldVisualId.DecalConcreteCrack?.004f:-.01f;
                var deckOverlay=new RenderTransform(anchor+offset+normal*lift,
                    Quaternion.Normalize(Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitY,item.RotationDegrees*MathF.PI/180),rotation)),scale);
                var groundOverlay=new RenderTransform(Ground(anchor+offset)+Vector3.UnitY*.04f,
                    Quaternion.CreateFromAxisAngle(Vector3.UnitY,item.RotationDegrees*MathF.PI/180+yaw),scale);
                result._bridgeOverlays.Add(new(item.Visual,new(item.Position.X,item.Position.Z),deckOverlay,groundOverlay));
            }


            Vector3[] ClearPath(Vector3 a,Vector3 b)
            {
                float length=Vector2.Distance(new(a.X,a.Z),new(b.X,b.Z));
                int segments=Math.Max(1,(int)MathF.Ceiling(length/8));
                var points=new Vector3[segments+1];
                for(int i=0;i<=segments;i++)
                {
                    Vector3 point=Vector3.Lerp(a,b,(float)i/segments);
                    float height=Ground(point).Y;
                    foreach(float lateral in CrossSamples)height=Math.Max(height,Ground(point+side*lateral).Y);
                    points[i]=point with { Y=height+Clearance };
                }
                for(int i=0;i<segments;i++)
                {
                    float lift=RequiredLift(points[i],points[i+1]);
                    points[i]+=Vector3.UnitY*lift;points[i+1]+=Vector3.UnitY*lift;
                }
                return points;
            }
            float RequiredLift(Vector3 a,Vector3 b)
            {
                float lift=0;
                for(int i=0;i<=16;i++)
                foreach(float lateral in CrossSamples)
                {
                    Vector3 point=Vector3.Lerp(a,b,i/16f)+side*lateral;
                    lift=Math.Max(lift,Ground(point).Y+Clearance-point.Y);
                }
                return lift>0?lift+.0001f:0;
            }
            void EmitPath(Vector3[] path)
            {
                for(int i=1;i<path.Length;i++)AddStrip(path[i-1],path[i],i>1,i<path.Length-1);
            }
            Quaternion Pose(Vector3 a,Vector3 b)
            {
                Vector3 delta=b-a;
                return Quaternion.CreateFromYawPitchRoll(yaw,-MathF.Atan2(delta.Y,new Vector2(delta.X,delta.Z).Length()),0);
            }
            void AddSurface(Vector3 a,Vector3 b)
            {
                result._surfaces.Add(new((a+b)*.5f,direction,Vector3.Transform(Vector3.UnitY,Pose(a,b)),
                    Vector2.Distance(new(a.X,a.Z),new(b.X,b.Z))*.5f,bridge));
            }
            void AddStrip(Vector3 a,Vector3 b,bool joinsBefore=false,bool joinsAfter=false)
            {
                Vector3 delta=b-a;
                Quaternion pose=Pose(a,b);
                Vector3 up=Vector3.Transform(Vector3.UnitY,pose);
                float gap=0;
                for(int i=0;i<=16;i++)
                foreach(float lateral in CrossSamples)
                {
                    Vector3 point=Vector3.Lerp(a,b,i/16f)+side*lateral;
                    gap=Math.Max(gap,point.Y-Ground(point).Y);
                }
                // Extend the existing solid slab and gravel support below the terrain, never float a thin tile.
                float roadHeight=Math.Max(.35f,(gap+Clearance)*up.Y/.08f);
                float shoulderHeight=Math.Max(.30f,(gap+Clearance)*up.Y/.06f);
                // Only inner joints overlap. The ends keep meeting deck, apron and road exactly.
                float before=joinsBefore?PieceOverlap*.5f:0,after=joinsAfter?PieceOverlap*.5f:0,length=delta.Length()+before+after;
                Vector3 floor=(a+b)*.5f+Vector3.Normalize(delta)*((after-before)*.5f);
                Add(floor-up*(.06f*roadHeight),pose,new(12,roadHeight,length),InfrastructurePresentationKind.RoadSegment);
                Vector3 shoulderRoot=floor+up*(.01f*shoulderHeight-.003f);
                Add(shoulderRoot-side*ShoulderOffset,pose,new(15,shoulderHeight,length),InfrastructurePresentationKind.RoadShoulder);
                Add(shoulderRoot+side*ShoulderOffset,pose,new(15,shoulderHeight,length),InfrastructurePresentationKind.RoadShoulder);
                AddSurface(a,b);
            }
        }
        if(RoadVisualNetwork.Create(map) is {} network)
        {
            result.AddRoadNetwork(network,terrain);
            foreach(var edge in map.RoadEdges)result._roadKeys.UnionWith([edge.Key,edge.Key+".shoulder.left",edge.Key+".shoulder.right"]);
            foreach(var node in map.RoadNodes)result._roadKeys.Add(node.Key+".surface");
            if(RoadVisualNetwork.IsPlace(map))result.AddPlaceStreets(map.Settlement,terrain);
            else result.AddStreets(map.Settlement,terrain);
            return result;
        }
        // Where streets join a road, its shoulder must not cover them.
        float drop=map.Settlement.Streets.Count>0?ShoulderDrop:0;
        foreach(var edge in map.RoadEdges)
        {
            if(map.Crossings.Any(x=>x.LogisticsEdgeKey==edge.Key))continue;
            result.AddRoad(edge.Key,map.RoadNodes.Single(x=>x.Key==edge.SourceNodeKey).Position,
                map.RoadNodes.Single(x=>x.Key==edge.DestinationNodeKey).Position,terrain,shoulderDrop:drop);
        }
        result.AddStreets(map.Settlement,terrain);
        foreach(var node in map.RoadNodes)result.AddRoadNode(node.Key,Ground(node.Position),terrain);
        return result;

        Vector3 Ground(Vector3 p)
        {
            if(!terrain.TrySampleHeight(p.X,p.Z,out float h)) throw new InvalidOperationException("Crossing visual lies outside terrain.");
            return p with { Y=h };
        }
        static RenderTransform Apron(Vector3 high,Vector3 low,Vector3 outward)
        {
            Vector3 delta=low-high;
            float depth=MathF.Sqrt(delta.LengthSquared()-.058f*.058f);
            float pitch=MathF.Atan2(-.058f,depth)-MathF.Atan2(delta.Y,8);
            Quaternion rotation=Quaternion.CreateFromYawPitchRoll(MathF.Atan2(outward.X,outward.Z),pitch,0);
            // Authored ramp endpoints: (0,.23,-.5) and (0,-.35,.5), Y scale .1.
            return new((high+low)*.5f-Vector3.Transform(new Vector3(0,-.006f,0),rotation),rotation,new(18,.1f,depth));
        }
        void Add(Vector3 position,Quaternion rotation,Vector3 scale,InfrastructurePresentationKind kind)
        {
            uint id=checked(0xE1000000u+(uint)result.Approaches.Count);
            result.Approaches.Add(new(new EntityId(id,1),new(position,rotation,scale),new(1),RenderMaterialHandle.Default,
                RenderVisibilityMask.World,id,InfrastructureFeature:new(kind,InfrastructurePresentationState.Operational)));
        }
    }

    /// <summary>
    /// The bridges of a real place: one deck for each section, end to end, with a pier under every joint that stands in the water. The ground
    /// of the simulation has the height of the deck.
    /// </summary>
    private void AddPlaceBridges(BattlefieldDefinition map,TerrainWorld terrain)
    {
        const float DeckWidth=26,DeckHeight=4,DeckTop=.72f,PierWidth=20,PierLength=4,PierInset=1.2f,PierSlab=.08f;
        var sheet=new PlaceWaterSheet(map,terrain);
        var nodes=map.RoadNodes.ToDictionary(x=>x.Key,x=>x.Position,StringComparer.Ordinal);
        var piers=new HashSet<string>(StringComparer.Ordinal);
        foreach(var crossing in map.Crossings)
        {
            var edge=map.GetRoadEdge(crossing.LogisticsEdgeKey);
            Vector3 start=Top(nodes[edge.SourceNodeKey]),end=Top(nodes[edge.DestinationNodeKey]),span=end-start;
            Vector3 direction=Vector3.Normalize(new(span.X,0,span.Z));
            float yaw=MathF.Atan2(direction.X,direction.Z),flat=new Vector2(span.X,span.Z).Length();
            Quaternion rotation=Quaternion.CreateFromYawPitchRoll(yaw,-MathF.Atan2(span.Y,flat),0);
            Vector3 normal=Vector3.Transform(Vector3.UnitY,rotation),middle=(start+end)*.5f;
            Crossings.Add(crossing.Key,new(middle-normal*DeckTop,rotation,new(DeckWidth,DeckHeight,span.Length()+PieceOverlap)));
            _surfaces.Add(new(middle,direction,normal,flat*.5f,true));
            _corridors.Add(new(middle,direction,flat*.5f,true));
            foreach(string key in new[]{edge.SourceNodeKey,edge.DestinationNodeKey})
            {
                Vector3 joint=Top(nodes[key]);
                if(sheet.Level(joint.X,joint.Z) is not {} level||!sheet.Ground.TrySampleHeight(joint.X,joint.Z,out float bed)||bed>=level||!piers.Add(key))continue;
                float top=joint.Y-PierInset,height=top-bed+1;
                uint id=checked(0xE1000000u+(uint)Approaches.Count);
                Approaches.Add(new(new EntityId(id,1),new(new(joint.X,top-height*.75f,joint.Z),Quaternion.CreateFromYawPitchRoll(yaw,0,0),new(PierWidth,height/PierSlab,PierLength)),
                    new(1),RenderMaterialHandle.Default,RenderVisibilityMask.World,id,InfrastructureFeature:new(InfrastructurePresentationKind.RoadSegment,InfrastructurePresentationState.Operational)));
            }
        }

        Vector3 Top(Vector3 point)=>terrain.TrySampleHeight(point.X,point.Z,out float height)?point with { Y=height+Clearance }:throw new InvalidOperationException("A bridge lies outside terrain.");
    }

    // Village and town streets lie just below the main road where they meet it.
    private void AddStreets(SettlementPlan plan,TerrainWorld terrain)
    {
        for(int i=0;i<plan.Streets.Count;i++)
        {
            var street=plan.Streets[i];
            AddRoad(FormattableString.Invariant($"street.{i}"),new(street.Start.X,0,street.Start.Y),new(street.End.X,0,street.End.Y),
                terrain,-RoadLevel*(1+i%2)*.5f,ShoulderDrop,street.WidthMeters);
        }
    }

    // The streets of a real place bend like its roads.
    private void AddPlaceStreets(SettlementPlan plan,TerrainWorld terrain)
    {
        foreach(var group in plan.Streets.GroupBy(street=>street.Width).OrderByDescending(group=>group.Key))
            AddRoadNetwork(RoadVisualNetwork.CreateExact(group.Select(street=>(street.Start,street.End))),terrain,
                FormattableString.Invariant($"street.{group.Key}"),group.Key/1000f,-RoadLevel);
    }

    private void AddRoadNetwork(RoadVisualNetwork network,TerrainWorld terrain,string name="network",float width=RoadWidth,float lift=0)
    {
        // Roads overlap where they meet. Different heights keep their surfaces from flickering, and every shoulder lies below them.
        var levels=new HashSet<(Vector2 Point,int Level)>();
        float reach=width*(JunctionReach/RoadWidth);
        for(int index=0;index<network.Roads.Count;index++)
        {
            Vector2[] road=network.Roads[index];
            int level=0;
            while(levels.Contains((road[0],level))||levels.Contains((road[^1],level)))level++;
            levels.Add((road[0],level));levels.Add((road[^1],level));
            for(int i=1;i<road.Length;i++)
            {
                Vector2 direction=Vector2.Normalize(road[i]-road[i-1]);
                Vector2 start=road[i-1]-direction*(i==1?reach:Miter(road[i-1]-road[i-2],direction));
                Vector2 end=road[i]+direction*(i==road.Length-1?reach:Miter(direction,road[i+1]-road[i]));
                // A road ends at the border.
                if(!terrain.TrySampleHeight(start.X,start.Y,out _))start=road[i-1];
                if(!terrain.TrySampleHeight(end.X,end.Y,out _))end=road[i];
                AddRoad(FormattableString.Invariant($"{name}.{index}.{i}"),new(start.X,0,start.Y),new(end.X,0,end.Y),terrain,lift+level*RoadLevel,level*RoadLevel+ShoulderDrop,width);
            }
        }

        // Lengthens both pieces at a bend until their outer edges meet.
        float Miter(Vector2 before,Vector2 after)
        {
            float cosine=Math.Clamp(Vector2.Dot(Vector2.Normalize(before),Vector2.Normalize(after)),-1,1);
            return Math.Min(reach,width*(10/RoadWidth)*MathF.Sqrt((1-cosine)/Math.Max(.0001f,1+cosine)));
        }
    }

    // One straight slab between two distant nodes would sink into hills and float over dips.
    private void AddRoad(string key,Vector3 start,Vector3 end,TerrainWorld terrain,float lift=0,float shoulderDrop=0,float width=RoadWidth)
    {
        Vector3 direction=new(end.X-start.X,0,end.Z-start.Z);
        float length=direction.Length();
        if(length<=.001f)return;
        direction/=length;
        Vector3 side=Vector3.Cross(Vector3.UnitY,direction);
        float yaw=MathF.Atan2(direction.X,direction.Z);
        int steps=Math.Max(1,(int)MathF.Ceiling(length/RoadStep));
        float step=length/steps;
        // Highest and lowest ground across the road, every half step.
        var high=new float[steps*2+1];var low=new float[steps*2+1];
        for(int i=0;i<high.Length;i++)
        {
            high[i]=float.MinValue;low[i]=float.MaxValue;
            foreach(float lateral in CrossSamples)
            {
                Vector3 point=start+direction*(i*step*.5f)+side*lateral;
                if(!terrain.TrySampleHeight(point.X,point.Z,out float height))continue;
                high[i]=Math.Max(high[i],height);low[i]=Math.Min(low[i],height);
            }
            if(high[i]==float.MinValue)throw new InvalidOperationException($"Road '{key}' lies outside terrain.");
        }
        // A joint clears its neighbourhood, so that the chord between two joints clears the middle.
        float Joint(int i)=>Math.Max(high[i*2],Math.Max(high[Math.Max(0,i*2-1)],high[Math.Min(steps*2,i*2+1)]))+Clearance+lift;
        var surfaces=new List<DrivingSurface>();
        for(int from=0;from<steps;)
        {
            int to=from+1;
            while(to<steps&&(to+1-from)*step<=LongestRoadPiece&&Fits(from,to+1))to++;
            Vector3 a=Point(from),b=Point(to),delta=b-a;
            Quaternion pose=Quaternion.CreateFromYawPitchRoll(yaw,-MathF.Atan2(delta.Y,(to-from)*step),0);
            Vector3 up=Vector3.Transform(Vector3.UnitY,pose);
            float gap=0;
            for(int i=from*2;i<=to*2;i++)gap=Math.Max(gap,Chord(from,to,i)-low[i]);
            float roadHeight=Math.Max(.35f,(gap+Clearance)*up.Y/.08f);
            float shoulderHeight=Math.Max(.30f,(gap+Clearance)*up.Y/.06f);
            Vector3 floor=(a+b)*.5f,shoulder=floor+up*(.01f*shoulderHeight-.003f-shoulderDrop);
            float verge=15*width/RoadWidth,offset=width*.6f-PieceOverlap;
            Add(floor-up*(.06f*roadHeight),new(width,roadHeight,delta.Length()+PieceOverlap),InfrastructurePresentationKind.RoadSegment);
            Add(shoulder-side*offset,new(verge,shoulderHeight,delta.Length()+PieceOverlap),InfrastructurePresentationKind.RoadShoulder);
            Add(shoulder+side*offset,new(verge,shoulderHeight,delta.Length()+PieceOverlap),InfrastructurePresentationKind.RoadShoulder);
            surfaces.Add(new(floor,direction,up,(to-from)*step*.5f,false));
            from=to;

            void Add(Vector3 position,Vector3 scale,InfrastructurePresentationKind kind)
            {
                uint id=checked(0xE2000000u+(uint)Roads.Count);
                Roads.Add(new(new EntityId(id,1),new(position,pose,scale),new(1),RenderMaterialHandle.Default,
                    RenderVisibilityMask.World,id,InfrastructureFeature:new(kind,InfrastructurePresentationState.Operational)));
            }
        }
        _roads.Add(new((start+end)*.5f,direction,length*.5f,[..surfaces]));
        _roadKeys.UnionWith([key,key+".shoulder.left",key+".shoulder.right"]);

        Vector3 Point(int i)=>(start+direction*(i*step)) with { Y=Joint(i) };
        float Chord(int from,int to,int half)=>float.Lerp(Joint(from),Joint(to),(half*.5f-from)/(to-from));
        bool Fits(int from,int to)
        {
            for(int i=from*2;i<=to*2;i++)
            {
                float height=Chord(from,to,i)-high[i];
                if(height<Clearance||height>LargestRoadGap+lift)return false;
            }
            return true;
        }
    }

    private void AddRoadNode(string key,Vector3 center,TerrainWorld terrain)
    {
        const float Reach=7;
        float Height(float x,float z)=>terrain.TrySampleHeight(center.X+x,center.Z+z,out float height)?height:center.Y;
        Vector3 normal=Vector3.Normalize(new(Height(-Reach,0)-Height(Reach,0),Reach*2,Height(0,-Reach)-Height(0,Reach)));
        float above=0,below=0;
        for(float z=-Reach;z<=Reach;z++)
        for(float x=-Reach;x<=Reach;x++)
        {
            float offset=Height(x,z)-PlaneHeight(center,normal,center+new Vector3(x,0,z));
            above=Math.Max(above,offset);below=Math.Min(below,offset);
        }
        // Slightly above the straight pieces that end here.
        float lift=above+Clearance+.02f;
        _roadNodes.Add(key+".surface",new(center+Vector3.UnitY*lift,normal,Math.Max(.35f,(lift-below)*normal.Y/.08f)));
    }

    /// <summary>Lays a curve or junction piece on the slope of its node.</summary>
    internal RenderTransform AlignRoadNode(in RenderTransform original,string key)
    {
        if(!_roadNodes.TryGetValue(key,out var node))return original;
        Vector3 axis=Vector3.Cross(Vector3.UnitY,node.Normal);
        Quaternion tilt=axis.LengthSquared()<1e-10f?Quaternion.Identity:
            Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis),MathF.Acos(Math.Clamp(node.Normal.Y,-1,1)));
        // The authored top lies at .07 after the catalog lift.
        return new(node.Top-node.Normal*(.07f*node.Thickness),Quaternion.Normalize(tilt*original.Rotation),original.Scale with { Y=node.Thickness });
    }

    /// <summary>The road entities of the simulation, which <see cref="Roads"/> replaces on screen.</summary>
    internal bool IsReplacedRoad(string key)=>_roadKeys.Contains(key);

    internal bool IsCoveredGroundWear(in RenderTransform original,WorldVisualId visual,bool bridgeOperational)
    {
        if(!bridgeOperational||visual!=WorldVisualId.DecalRoadWear)return false;
        foreach(var overlay in _bridgeOverlays)
            if(overlay.Visual==visual&&Vector2.Distance(new(original.Position.X,original.Position.Z),overlay.Original)<=.001f)return true;
        return false;
    }

    internal RenderTransform AlignBridgeOverlay(in RenderTransform original,WorldVisualId visual,bool bridgeOperational=true)
    {
        foreach(var overlay in _bridgeOverlays)
        {
            if(overlay.Visual!=visual || Vector2.Distance(new(original.Position.X,original.Position.Z),overlay.Original)>.001f)continue;
            return bridgeOperational?overlay.Deck:overlay.Ground;
        }
        return original;
    }

    private EntityId[] _crossingEntities = [];

    internal void FollowCrossings(IEnumerable<EntityId> crossings) => _crossingEntities = crossings.ToArray();

    /// <summary>Which kinds of crossing can be used now.</summary>
    internal void ReadCrossings(EntityRegistry entities, out bool bridgeOperational, out bool fordOperational)
    {
        bridgeOperational = fordOperational = false;
        foreach (EntityId crossing in _crossingEntities)
        {
            if (!entities.TryGetComponent(crossing, out StrategicInfrastructureState state) ||
                state.State != StrategicInfrastructureOperationalState.Operational ||
                !entities.TryGetComponent(crossing, out InfrastructurePresentationIdentity identity)) continue;
            bridgeOperational |= identity.Kind == InfrastructurePresentationKind.RoadBridge;
            fordOperational |= identity.Kind == InfrastructurePresentationKind.Ford;
        }
    }

    internal RenderTransform GroundTruck(in RenderTransform transform,bool cargo,bool bridgeOperational,bool fordOperational)
    {
        if(!TryDrivingSurface(transform.Position,out float height,out Vector3 normal,bridgeOperational,fordOperational)) return transform;
        Vector3 forward=Vector3.Transform(Vector3.UnitZ,transform.Rotation);
        forward=Vector3.Normalize(forward-normal*Vector3.Dot(forward,normal));
        Vector3 right=Vector3.Normalize(Vector3.Cross(normal,forward));
        Matrix4x4 basis=new(right.X,right.Y,right.Z,0,normal.X,normal.Y,normal.Z,0,forward.X,forward.Y,forward.Z,0,0,0,0,1);
        float offset=cargo?TruckOffsets.Cargo:TruckOffsets.Supply;
        return transform with { Position=transform.Position with { Y=height+offset/normal.Y },Rotation=Quaternion.CreateFromRotationMatrix(basis) };
    }

    internal bool TryDrivingSurface(Vector3 point,out float height,out Vector3 normal,bool bridgeOperational=true,bool fordOperational=true)
    {
        foreach(var corridor in _corridors)
        {
            if(corridor.Bridge?!bridgeOperational:!fordOperational)continue;
            Vector3 delta=point-corridor.Center;
            if(MathF.Abs(Vector3.Dot(delta,corridor.Direction))>corridor.HalfLength+.001f ||
                MathF.Abs(Vector3.Dot(delta,Vector3.Cross(Vector3.UnitY,corridor.Direction)))>6)continue;
            foreach(var surface in _surfaces)
            {
                if(surface.Bridge!=corridor.Bridge)continue;
                if(MathF.Abs(Vector3.Dot(point-surface.Center,surface.Direction))>surface.HalfLength+.001f)continue;
                normal=surface.Normal;height=PlaneHeight(surface.Center,normal,point);return true;
            }
        }
        foreach(var road in _roads)
        {
            Vector3 delta=point-road.Center;
            if(MathF.Abs(Vector3.Dot(delta,road.Direction))>road.HalfLength||
                MathF.Abs(Vector3.Dot(delta,Vector3.Cross(Vector3.UnitY,road.Direction)))>6)continue;
            foreach(var surface in road.Pieces)
            {
                if(MathF.Abs(Vector3.Dot(point-surface.Center,surface.Direction))>surface.HalfLength+.001f)continue;
                normal=surface.Normal;height=PlaneHeight(surface.Center,normal,point);return true;
            }
        }
        height=0;normal=Vector3.UnitY;return false;
    }
    private static float PlaneHeight(Vector3 center,Vector3 normal,Vector3 point)=>
        center.Y-(normal.X*(point.X-center.X)+normal.Z*(point.Z-center.Z))/normal.Y;
    private static (float Cargo,float Supply) CreateTruckOffsets()
    {
        var units=DirectorateContent.CreateUnitCatalog();
        return (units[UnitIds.CargoTruck].Movement.HeightOffset,units[UnitIds.SupplyTruck].Movement.HeightOffset);
    }
}
