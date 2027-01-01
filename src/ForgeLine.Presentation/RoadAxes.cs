using System.Numerics;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>How far a road goes on beyond its last point, and how much farther its shoulders do on the outer side of the corner.</summary>
/// <param name="Open">No other road is there.</param>
/// <param name="Closed">A shoulder runs across the end, because at least a part of it meets no other road.</param>
internal readonly record struct RoadEnd(float Road,float Left=0,float Right=0,bool Open=false,bool Closed=false);

/// <summary>The middle lines of all roads and streets of a map as they are drawn, and how they meet.</summary>
internal sealed class RoadAxes
{
    internal const float RoadWidth=12;
    private const float CellMeters=64,SharpestReach=1.5f;
    // A street that stops just before or just behind another road ends on it.
    private const float LargestGap=12,LargestOverhang=16;
    internal readonly record struct Axis(Vector2 Start,Vector2 End,float Width);
    private readonly Dictionary<(int X,int Z),List<Axis>> _cells=[];

    /// <summary>The roads, where they are smooth lines instead of straight sections.</summary>
    internal RoadVisualNetwork? Roads { get; private init; }
    /// <summary>The streets of a real place, which bend like its roads.</summary>
    internal IReadOnlyList<(RoadVisualNetwork Lines,float Width)> StreetNetworks { get; private init; }=[];
    /// <summary>The straight streets of a village or town.</summary>
    internal IReadOnlyList<Axis> Streets { get; private set; }=[];

    internal static RoadAxes Of(BattlefieldDefinition map)
    {
        bool place=RoadVisualNetwork.IsPlace(map);
        RoadVisualNetwork? roads=RoadVisualNetwork.Create(map);
        var result=new RoadAxes
        {
            Roads=place?roads:roads?.WithoutSpurs(),
            StreetNetworks=!place?[]:[..map.Settlement.Streets.GroupBy(street=>street.Width).OrderByDescending(group=>group.Key)
                .Select(group=>(RoadVisualNetwork.CreateExact(group.Select(street=>(street.Start,street.End))),group.Key/1000f))]
        };
        if(result.Roads is {} network)result.Add(network,RoadWidth);
        foreach(var (lines,width) in result.StreetNetworks)result.Add(lines,width);
        var nodes=map.RoadNodes.ToDictionary(node=>node.Key,node=>new Vector2(node.Position.X,node.Position.Z),StringComparer.Ordinal);
        foreach(var edge in map.RoadEdges)
            if(result.Roads is null||!place&&map.Crossings.Any(crossing=>crossing.LogisticsEdgeKey==edge.Key))
                result.Add(new(nodes[edge.SourceNodeKey],nodes[edge.DestinationNodeKey],RoadWidth));
        if(place)return result;
        Axis[] streets=[..map.Settlement.Streets.Select(street=>new Axis(street.Start,street.End,street.WidthMeters))];
        var all=new RoadAxes();
        foreach(Axis axis in result._cells.Values.SelectMany(list=>list).Distinct().Concat(streets))all.Add(axis);
        for(int i=0;i<streets.Length;i++)
        {
            var (start,end,width)=streets[i];
            Vector2 direction=Vector2.Normalize(end-start),from=all.Fit(start,direction,streets[i]),to=all.Fit(end,-direction,streets[i]);
            if(Vector2.Dot(to-from,direction)>width*2)streets[i]=new(from,to,width);
        }
        result.Streets=streets;
        foreach(Axis street in streets)result.Add(street);
        return result;
    }

    /// <summary>Where a street ends in the open, and the way it leads there.</summary>
    internal IEnumerable<(Vector2 Point,Vector2 Way,float Width)> OpenEnds()
    {
        foreach(var (start,end,width) in Streets)
        {
            Vector2 direction=Vector2.Normalize(end-start);
            if(End(start,direction,width).Open)yield return (start,-direction,width);
            if(End(end,-direction,width).Open)yield return (end,direction,width);
        }
    }

    /// <summary>Whether something round lies on a road.</summary>
    internal bool Covers(Vector2 point,float radius)=>(_cells.GetValueOrDefault(Cell(point))??[])
        .Any(axis=>RoadVisualNetwork.DistanceToSegment(point,axis.Start,axis.End)<axis.Width*.5f+radius);

    private void Add(RoadVisualNetwork network,float width)
    {
        foreach(Vector2[] road in network.Roads)
            for(int i=1;i<road.Length;i++)Add(new(road[i-1],road[i],width));
    }

    private void Add(Axis axis)
    {
        if(axis.Start==axis.End)return;
        int steps=Math.Max(1,(int)MathF.Ceiling(Vector2.Distance(axis.Start,axis.End)/(CellMeters*.5f)));
        var cells=new HashSet<(int,int)>();
        for(int i=0;i<=steps;i++)
        {
            Vector2 point=Vector2.Lerp(axis.Start,axis.End,(float)i/steps);
            for(int z=-1;z<=1;z++)for(int x=-1;x<=1;x++)cells.Add(Cell(point+new Vector2(x,z)*(CellMeters*.5f)));
        }
        foreach(var cell in cells)
        {
            if(!_cells.TryGetValue(cell,out var list))_cells.Add(cell,list=[]);
            list.Add(axis);
        }
    }

    internal static (int X,int Z) Cell(Vector2 point)=>((int)MathF.Floor(point.X/CellMeters),(int)MathF.Floor(point.Y/CellMeters));

    private Vector2 Fit(Vector2 point,Vector2 direction,Axis street)
    {
        if(!End(point,direction,street.Width).Open)return point;
        float best=float.MaxValue;
        foreach(Axis axis in _cells.GetValueOrDefault(Cell(point))??[])
        {
            if(axis==street)continue;
            Vector2 along=Vector2.Normalize(axis.End-axis.Start),offset=axis.Start-point;
            float sine=direction.X*along.Y-direction.Y*along.X;
            if(MathF.Abs(sine)<.35f)continue;
            // Positive values lie back along the street.
            float back=(offset.X*along.Y-offset.Y*along.X)/sine,position=Vector2.Dot(direction*back-offset,along),half=axis.Width*.5f;
            if(position<-half||position>Vector2.Distance(axis.Start,axis.End)+half||back>LargestOverhang+half||back<-LargestGap-half)continue;
            if(MathF.Abs(back)<MathF.Abs(best))best=back;
        }
        return best==float.MaxValue?point:point+direction*best;
    }

    /// <summary>The end of a road at a point. The road lies in the given direction from there. Its own bends are no other roads.</summary>
    internal RoadEnd End(Vector2 point,Vector2 direction,float width,Vector2[]? bends=null)
    {
        // The angle from this road to the next one on its left and right.
        float left=MathF.Tau,right=MathF.Tau,leftWidth=width,rightWidth=width;
        bool joined=false;
        foreach(Axis axis in _cells.GetValueOrDefault(Cell(point))??[])
        {
            Vector2 along=axis.End-axis.Start;
            float length=along.Length(),position=Vector2.Dot(point-axis.Start,along)/length;
            along/=length;
            if(RoadVisualNetwork.DistanceToSegment(point,axis.Start,axis.End)>axis.Width*.5f)continue;
            if(Itself(axis))continue;
            if(bends is not null&&axis.Start!=point&&axis.End!=point&&bends.Contains(axis.Start)&&bends.Contains(axis.End))continue;
            joined=true;
            if(position<=length-axis.Width*.5f)Meet(along,axis.Width);
            if(position>=axis.Width*.5f)Meet(-along,axis.Width);
        }
        if(!joined)return new(0,Open:true,Closed:true);
        float road=Math.Max(Reach(left,width,leftWidth),Reach(right,width,rightWidth));
        return new(road,Outer(left,leftWidth),Outer(right,rightWidth),Closed:!Meets(-.5f)||!Meets(0)||!Meets(.5f));

        bool Itself(Axis axis)
        {
            float along=Vector2.Dot(Vector2.Normalize(axis.End-axis.Start),direction);
            return along>.9999f&&Vector2.Distance(point,axis.Start)<.01f||along<-.9999f&&Vector2.Distance(point,axis.End)<.01f;
        }

        // Two streets that are shifted sideways against each other leave a part of their ends bare.
        bool Meets(float across)
        {
            Vector2 beyond=point-direction*(road+.3f)+new Vector2(-direction.Y,direction.X)*(across*width);
            return (_cells.GetValueOrDefault(Cell(point))??[]).Any(axis=>!Itself(axis)&&RoadVisualNetwork.DistanceToSegment(beyond,axis.Start,axis.End)<axis.Width*.7f);
        }

        void Meet(Vector2 other,float otherWidth)
        {
            float angle=MathF.Atan2(direction.X*other.Y-direction.Y*other.X,Vector2.Dot(direction,other));
            if(angle<0)angle+=MathF.Tau;
            if(angle<left){left=angle;leftWidth=otherWidth;}
            if(MathF.Tau-angle<right){right=MathF.Tau-angle;rightWidth=otherWidth;}
        }
        // A shoulder is a fifth of the road wide.
        float Outer(float angle,float otherWidth)=>Math.Max(0,Reach(angle,width*1.4f,otherWidth*1.4f)-road);
        // Where the outer edges of two roads meet, measured from the point where their middles do.
        static float Reach(float angle,float own,float other)
        {
            if(angle<=MathF.PI+.01f)return 0;
            float inner=MathF.Tau-angle;
            return Math.Clamp((other+own*MathF.Cos(inner))*.5f/MathF.Max(.0001f,MathF.Sin(inner)),0,Math.Max(own,other)*.5f*SharpestReach);
        }
    }
}
