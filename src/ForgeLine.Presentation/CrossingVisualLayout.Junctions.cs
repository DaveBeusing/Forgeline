using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

// Roads are straight pieces. This part joins them: outer corners are filled, and no shoulder runs across another road.
internal sealed partial class CrossingVisualLayout
{
    private const float VisibleStep=.015f,SmallestPiece=.1f,ShortestPart=.4f;
    private RoadAxes _axes=null!;
    private RoadEnd End(Vector2 point,Vector2 direction,float width,Vector2[]? bends=null)=>_axes.End(point,direction,width,bends);

    private void AddJoinedRoad(string key,Vector2 start,Vector2 end,TerrainWorld terrain,float lift,float shoulderDrop,float width)
    {
        if(start==end)return;
        Vector2 direction=Vector2.Normalize(end-start);
        AddJoinedRoad(key,start,end,terrain,lift,shoulderDrop,width,End(start,direction,width),End(end,-direction,width));
    }

    private void AddJoinedRoad(string key,Vector2 start,Vector2 end,TerrainWorld terrain,float lift,float shoulderDrop,float width,RoadEnd first,RoadEnd last)
    {
        Vector2 direction=Vector2.Normalize(end-start),from=start-direction*first.Road,to=end+direction*last.Road;
        // A road ends at the border.
        if(!Inside(start,-direction,first)){from=start;first=default;}
        if(!Inside(end,direction,last)){to=end;last=default;}
        AddRoad(key,new(from.X,0,from.Y),new(to.X,0,to.Y),terrain,lift,shoulderDrop,width,first,last);

        bool Inside(Vector2 point,Vector2 way,RoadEnd finish)
        {
            Vector2 far=point+way*(finish.Road+Math.Max(Math.Max(finish.Left,finish.Right),width*.2f));
            return terrain.TrySampleHeight(far.X,far.Y,out _);
        }
    }

    // The roads to bridges and fords keep their exact ends. Where they meet another road at an angle, a short piece fills the corner.
    private void JoinApproaches(BattlefieldDefinition map,TerrainWorld terrain,float shoulderDrop)
    {
        if(RoadVisualNetwork.IsPlace(map))return;
        var nodes=map.RoadNodes.ToDictionary(x=>x.Key,x=>x.Position,StringComparer.Ordinal);
        foreach(var crossing in map.Crossings)
        {
            var edge=map.GetRoadEdge(crossing.LogisticsEdgeKey);
            Vector3 a=nodes[edge.SourceNodeKey],b=nodes[edge.DestinationNodeKey];
            Fill(new(a.X,a.Z),new(b.X,b.Z),crossing.Key+".start");
            Fill(new(b.X,b.Z),new(a.X,a.Z),crossing.Key+".end");
        }

        void Fill(Vector2 node,Vector2 other,string key)
        {
            Vector2 direction=Vector2.Normalize(other-node);
            RoadEnd end=End(node,direction,RoadWidth);
            if(end.Road>PieceOverlap)AddJoinedRoad(key,node,node+direction*PieceOverlap,terrain,0,shoulderDrop,RoadWidth,end,default);
        }
    }

    // Cuts every shoulder where another road covers it, and lowers the rest of a slanting cut below that road.
    private void TrimShoulders(TerrainWorld terrain,float lowest)
    {
        var roads=new Dictionary<(int,int),List<Slab>>();
        foreach(RenderInstance item in Roads.Concat(Approaches))
        {
            if(item.InfrastructureFeature.Kind!=InfrastructurePresentationKind.RoadSegment)continue;
            Slab slab=Slab.Of(item);
            var cells=new HashSet<(int,int)>();
            for(int i=0;i<=4;i++)for(int k=-1;k<=1;k+=2)cells.Add(RoadAxes.Cell(slab.Center+slab.Forward*(slab.HalfLength*(i*.5f-1))+slab.Side*(slab.HalfWidth*k)));
            foreach(var cell in cells)
            {
                if(!roads.TryGetValue(cell,out var list))roads.Add(cell,list=[]);
                list.Add(slab);
            }
        }
        Trim(Roads,0xE2000000u);
        Trim(Approaches,0xE1000000u);

        void Trim(List<RenderInstance> pieces,uint firstIdentity)
        {
            RenderInstance[] all=[..pieces];
            pieces.Clear();
            foreach(RenderInstance item in all)
            {
                if(item.InfrastructureFeature.Kind!=InfrastructurePresentationKind.RoadShoulder){Keep(item);continue;}
                Slab shoulder=Slab.Of(item);
                var covered=new List<(float From,float To)>();
                var touched=new List<(float From,float To,float Drop,float Left,float Right)>();
                var near=new HashSet<Slab>();
                for(int i=0;i<=4;i++)for(int k=-1;k<=1;k+=2)
                    near.UnionWith(roads.GetValueOrDefault(RoadAxes.Cell(shoulder.Center+shoulder.Forward*(shoulder.HalfLength*(i*.5f-1))+shoulder.Side*(shoulder.HalfWidth*k)))??[]);
                foreach(Slab road in near)
                    if(shoulder.Under(road,out var touch,out var cover)){touched.Add(touch);if(cover.To>cover.From)covered.Add(cover);}
                if(touched.Count==0){Keep(item);continue;}
                float[] cuts=[..touched.SelectMany(t=>new[]{t.From,t.To}).Concat(covered.SelectMany(c=>new[]{c.From,c.To})).Append(-shoulder.HalfLength).Append(shoulder.HalfLength).Order()];
                float from=cuts[0],drop=float.NaN;
                for(int i=1;i<=cuts.Length;i++)
                {
                    float next=float.NaN;
                    if(i<cuts.Length)
                    {
                        if(cuts[i]-cuts[i-1]<1e-4f)continue;
                        float middle=(cuts[i]+cuts[i-1])*.5f;
                        next=covered.Any(c=>c.From<=middle&&middle<=c.To)?float.NaN:touched.Where(t=>t.From<=middle&&middle<=t.To).Select(t=>t.Drop).DefaultIfEmpty(0).Max();
                    }
                    if(next.Equals(drop))continue;
                    Emit(from,i<cuts.Length?cuts[i-1]:cuts[^1],drop);
                    from=cuts[i-1];drop=next;
                }

                void Emit(float a,float b,float down)
                {
                    if(float.IsNaN(down)||b-a<SmallestPiece)return;
                    Vector3 forward=Vector3.Transform(Vector3.UnitZ,item.Transform.Rotation);
                    float slope=item.Transform.Scale.Z*.5f/shoulder.HalfLength,width=shoulder.HalfWidth*2;
                    if(down>0)
                    {
                        // Shorter parts need less, so that hardly any sinks into the ground.
                        float room=shoulder.AboveGround(terrain,a,b)-lowest;
                        if(down>room&&b-a>ShortestPart)
                        {
                            float middle=(a+b)*.5f;
                            Emit(a,middle,Needed(a,middle,out _,out _));Emit(middle,b,Needed(middle,b,out _,out _));
                            return;
                        }
                        if(down>room)
                        {
                            // The part beside the other road stays above the ground.
                            Needed(a,b,out float left,out float right);
                            float before=left+width*.5f,after=width*.5f-right;
                            if(Math.Max(before,after)>=SmallestPiece)Place(0,Math.Max(before,after),before>=after?-1:1);
                        }
                    }
                    Place(down,width,0);

                    void Place(float lower,float part,int edge)
                    {
                        Vector3 side=Vector3.Transform(Vector3.UnitX,item.Transform.Rotation);
                        Keep(item with { Transform=item.Transform with
                        {
                            Position=item.Transform.Position+forward*((a+b)*.5f*slope)+side*(edge*(width-part)*.5f)-Vector3.UnitY*lower,
                            Scale=item.Transform.Scale with { X=item.Transform.Scale.X*part/width,Z=(b-a)*slope }
                        } });
                    }
                }

                float Needed(float a,float b,out float left,out float right)
                {
                    Slab part=shoulder with { Center=shoulder.Center+shoulder.Forward*((a+b)*.5f),HalfLength=(b-a)*.5f };
                    float most=0;
                    left=float.MaxValue;right=float.MinValue;
                    foreach(Slab road in near)
                        if(part.Under(road,out var touch,out _)){most=Math.Max(most,touch.Drop);left=Math.Min(left,touch.Left);right=Math.Max(right,touch.Right);}
                    return most;
                }
            }

            void Keep(RenderInstance item)
            {
                uint id=checked(firstIdentity+(uint)pieces.Count);
                pieces.Add(item with { Entity=new(id,1),DebugIdentity=id });
            }
        }
    }

    /// <summary>The top of a road or shoulder, seen from above.</summary>
    private readonly record struct Slab(Vector2 Center,Vector2 Forward,Vector2 Side,float HalfWidth,float HalfLength,Vector3 Top,Vector3 Normal)
    {
        internal static Slab Of(RenderInstance item)
        {
            bool shoulder=item.InfrastructureFeature.Kind==InfrastructurePresentationKind.RoadShoulder;
            Matrix4x4 world=InfrastructurePresentationCatalog.AdjustWorldTransform(item.InfrastructureFeature,item.Transform.ToMatrix());
            Vector3 top=Vector3.Transform(new(0,shoulder?-.43f:-.42f,0),world);
            Vector3 forward=Vector3.Transform(Vector3.UnitZ,item.Transform.Rotation),side=Vector3.Transform(Vector3.UnitX,item.Transform.Rotation);
            Vector2 along=new(forward.X,forward.Z);
            return new(new(top.X,top.Z),Vector2.Normalize(along),Vector2.Normalize(new(side.X,side.Z)),item.Transform.Scale.X*(shoulder?.08f:.5f),
                item.Transform.Scale.Z*.5f*along.Length(),top,Vector3.Transform(Vector3.UnitY,item.Transform.Rotation));
        }

        private float Height(Vector2 point)=>PlaneHeight(Top,Normal,new(point.X,0,point.Y));

        /// <summary>The least height of a part above the ground.</summary>
        internal float AboveGround(TerrainWorld terrain,float from,float to)
        {
            float least=float.MaxValue;
            for(int i=0;i<=8;i++)
            for(int side=-1;side<=1;side++)
            {
                Vector2 point=World(new(HalfWidth*side,from+(to-from)*i/8));
                if(terrain.TrySampleHeight(point.X,point.Y,out float ground))least=Math.Min(least,Height(point)-ground);
            }
            return least;
        }

        /// <summary>Which part of this shoulder touches a road that does not lie clearly above it, and which part the road covers in full width.</summary>
        internal bool Under(Slab road,out (float From,float To,float Drop,float Left,float Right) touch,out (float From,float To) cover)
        {
            touch=default;cover=(float.MaxValue,float.MinValue);
            float reach=HalfWidth+HalfLength+road.HalfWidth+road.HalfLength;
            if(Vector2.DistanceSquared(Center,road.Center)>reach*reach)return false;
            // The road beside its own shoulder only touches it.
            Vector2 half=new(road.HalfWidth-PieceOverlap-.005f,road.HalfLength);
            Span<Vector2> shape=stackalloc Vector2[16];Span<Vector2> buffer=stackalloc Vector2[16];
            shape[0]=new(-HalfWidth,-HalfLength);shape[1]=new(HalfWidth,-HalfLength);shape[2]=new(HalfWidth,HalfLength);shape[3]=new(-HalfWidth,HalfLength);
            int count=4;
            for(int edge=0;edge<4&&count>0;edge++)
            {
                Vector2 normal=edge<2?road.Side:road.Forward;
                if(edge%2==1)normal=-normal;
                float limit=edge<2?half.X:half.Y;
                int kept=0;
                for(int i=0;i<count;i++)
                {
                    Vector2 a=shape[i],b=shape[(i+1)%count];
                    float before=limit-Vector2.Dot(World(a)-road.Center,normal),after=limit-Vector2.Dot(World(b)-road.Center,normal);
                    if(before>=0)buffer[kept++]=a;
                    if(before>=0!=after>=0)buffer[kept++]=Vector2.Lerp(a,b,before/(before-after));
                }
                buffer[..kept].CopyTo(shape);count=kept;
            }
            if(count<3)return false;
            float from=float.MaxValue,to=float.MinValue,drop=float.MinValue,left=float.MaxValue,right=float.MinValue;
            Span<float> low=[float.MaxValue,float.MaxValue],high=[float.MinValue,float.MinValue];
            foreach(Vector2 corner in shape[..count])
            {
                from=Math.Min(from,corner.Y);to=Math.Max(to,corner.Y);left=Math.Min(left,corner.X);right=Math.Max(right,corner.X);
                Vector2 point=World(corner);
                drop=Math.Max(drop,Height(point)-road.Height(point)+VisibleStep);
                for(int side=0;side<2;side++)
                    if(MathF.Abs(corner.X-(side==0?-HalfWidth:HalfWidth))<.001f){low[side]=Math.Min(low[side],corner.Y);high[side]=Math.Max(high[side],corner.Y);}
            }
            if(drop<=0||to-from<SmallestPiece)return false;
            touch=(from,to,drop,left,right);cover=(Math.Max(low[0],low[1]),Math.Min(high[0],high[1]));
            return true;
        }

        private Vector2 World(Vector2 local)=>Center+Side*local.X+Forward*local.Y;
    }
}
