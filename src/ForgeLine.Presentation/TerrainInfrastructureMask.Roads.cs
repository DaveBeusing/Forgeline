using System.Numerics;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

public sealed partial class TerrainInfrastructureMask
{
    // Road graphs contain navigation-sized pieces. Join contiguous collinear
    // centerlines before indexing visual regions; gameplay geometry is untouched.
    public static TerrainInfrastructureMask FromRoadSegments(
        IEnumerable<(Vector2 Start,Vector2 End)> segments,float widthMeters,float featherMeters=4)
    {
        ArgumentNullException.ThrowIfNull(segments);
        if(!float.IsFinite(widthMeters)||widthMeters<=0||!float.IsFinite(featherMeters)||featherMeters is <0 or >1024)
            throw new ArgumentOutOfRangeException(nameof(widthMeters));
        var source=segments.Take(MaximumRegions+1).ToArray();
        if(source.Length>MaximumRegions)throw new ArgumentException("Road segment input exceeds its budget.",nameof(segments));
        var groups=new Dictionary<(long X,long Z,long Line),List<RoadInterval>>();
        foreach(var item in source)
        {
            var a=Millimeters(item.Start);var b=Millimeters(item.End);
            long dx=b.X-a.X,dz=b.Z-a.Z,divisor=Gcd(Math.Abs(dx),Math.Abs(dz));
            if(divisor==0)throw new ArgumentException("Road endpoints must differ at millimeter precision.",nameof(segments));
            dx/=divisor;dz/=divisor;
            if(dx<0||dx==0&&dz<0){dx=-dx;dz=-dz;}
            long line=checked(dx*a.Z-dz*a.X);
            long from=checked(dx*a.X+dz*a.Z),to=checked(dx*b.X+dz*b.Z);
            Vector2 start=Point(a),end=Point(b);
            if(from>to){(from,to)=(to,from);(start,end)=(end,start);}
            if(!groups.TryGetValue((dx,dz,line),out var group))groups.Add((dx,dz,line),group=[]);
            group.Add(new(from,to,start,end));
        }
        var output=new List<TerrainBlendRegion>();
        foreach(var group in groups.OrderBy(g=>g.Key.X).ThenBy(g=>g.Key.Z).ThenBy(g=>g.Key.Line))
        {
            var ordered=group.Value.OrderBy(i=>i.From).ThenBy(i=>i.To).ToArray();
            var current=ordered[0];
            for(int index=1;index<ordered.Length;index++)
            {
                var next=ordered[index];
                if(next.From>current.To){Add(current);current=next;}
                else if(next.To>current.To)current=current with {To=next.To,End=next.End};
            }
            Add(current);
        }
        return new(output);

        // Outward 1 mm per side covers endpoint quantization. The existing road
        // feather, control-cell inflation and four-layer admission remain intact.
        void Add(RoadInterval road)=>output.Add(Road(road.Start,road.End,widthMeters+.002f,featherMeters));
    }

    /// <summary>
    /// Bare earth along the roads and around the starting bases of a generated map. Only dirt is used: natural ground needs
    /// grass, dirt, mud and rock at most, so a chunk never exceeds its four materials.
    /// </summary>
    public static TerrainInfrastructureMask ForGeneratedMap(BattlefieldDefinition map)
    {
        ArgumentNullException.ThrowIfNull(map);
        var regions=new List<TerrainBlendRegion>();
        RoadAxes axes=RoadAxes.Of(map);
        if(axes.Roads is {} network)
            foreach(var line in network.Lines)
                for(int i=1;i<line.Length;i++)
                    regions.Add(Verge(line[i-1],line[i]));
        regions.AddRange(BaseGround(map));
        regions.AddRange(CrossingGround(map));
        regions.AddRange(SettledGround(map.Settlement));
        regions.AddRange(TrackGround(axes));
        return new(regions.Distinct());
    }

    /// <summary>The same bare earth for an authored map, whose links are complete road sections, and around its deposits.</summary>
    internal static IEnumerable<TerrainBlendRegion> ForAuthoredMap(BattlefieldDefinition map)
    {
        ArgumentNullException.ThrowIfNull(map);
        var nodes=map.RoadNodes.ToDictionary(n=>n.Key,n=>new Vector2(n.Position.X,n.Position.Z),StringComparer.Ordinal);
        return map.RoadEdges.Select(e=>Verge(nodes[e.SourceNodeKey],nodes[e.DestinationNodeKey]))
            .Concat(BaseGround(map))
            .Concat(CrossingGround(map))
            .Concat(map.Resources.Select(r=>new TerrainBlendRegion(TerrainMaterialSlot.Dirt,new(r.Center.X,r.Center.Z),
                new(r.HalfExtents.X*.4f,r.HalfExtents.Z*.3f),r.HalfExtents.X*.7f,.3f,.35f)))
            .Concat(SettledGround(map.Settlement)).Concat(RailwayGround(map.Settlement)).Concat(TrackGround(RoadAxes.Of(map)));
    }

    /// <summary>A street that leads to no other road goes on as a worn track that fades into the meadow.</summary>
    internal static IEnumerable<TerrainBlendRegion> TrackGround(RoadAxes axes)
    {
        foreach(var (point,way,width) in axes.OpenEnds())
        {
            yield return Road(point-way*4,point+way*14,width*.9f,4) with { Slot=TerrainMaterialSlot.Dirt,Strength=.75f };
            yield return Road(point+way*14,point+way*30,width*.5f,7) with { Slot=TerrainMaterialSlot.Dirt,Strength=.5f };
        }
    }

    /// <summary>Gravel where many tracks lie side by side, as in stations and yards.</summary>
    private static IEnumerable<TerrainBlendRegion> RailwayGround(SettlementPlan plan)
    {
        const float Cell=32;
        const int Tracks=6;
        ushort track=SettlementCatalog.IndexOf("rail_track");
        return plan.Objects.Where(item=>item.Model==track).GroupBy(item=>(X:(int)(item.X/1000f/Cell),Z:(int)(item.Z/1000f/Cell))).Where(cell=>cell.Count()>=Tracks)
            .OrderBy(cell=>cell.Key.Z).ThenBy(cell=>cell.Key.X)
            .Select(cell=>new TerrainBlendRegion(TerrainMaterialSlot.Gravel,new((cell.Key.X+.5f)*Cell,(cell.Key.Z+.5f)*Cell),new(Cell*.4f,Cell*.4f),Cell*.5f,0,.8f));
    }

    private static TerrainBlendRegion Verge(Vector2 from,Vector2 to)=>
        Road(from,to,VergeWidth,VergeFeather) with { Slot=TerrainMaterialSlot.Dirt,Strength=.4f };
    internal static IEnumerable<TerrainBlendRegion> BaseGround(BattlefieldDefinition map)=>map.Starts.Select(start=>
        new TerrainBlendRegion(TerrainMaterialSlot.Dirt,new(start.CommandCorePosition.X,start.CommandCorePosition.Z),new(34,26),44,.3f,.6f));

    /// <summary>Everyone has to pass a crossing, so the ground in front of it is worn on both sides.</summary>
    internal static IEnumerable<TerrainBlendRegion> CrossingGround(BattlefieldDefinition map)=>map.Crossings.Select(crossing=>
    {
        Vector3 center=(crossing.PassageBounds.Minimum+crossing.PassageBounds.Maximum)*.5f,half=(crossing.PassageBounds.Maximum-crossing.PassageBounds.Minimum)*.5f;
        return new TerrainBlendRegion(TerrainMaterialSlot.Dirt,new(center.X,center.Z),new(half.X+6,half.Z+6),26,0,.55f);
    });

    // Many small gardens or fields in one place must not use up the regions of a terrain chunk.
    private const int MaximumSettledRegionsPerChunk=24;
    private const float ChunkMeters=256;

    internal static IEnumerable<TerrainBlendRegion> SettledGround(SettlementPlan plan)
    {
        var used=new Dictionary<(int X,int Z),int>();
        foreach(var ground in plan.Grounds)
        {
            Vector2 center=new(ground.X/1000f,ground.Z/1000f),half=new(ground.HalfWidth/1000f,ground.HalfDepth/1000f);
            var (feather,strength)=ground.Kind switch
            {
                SettlementGroundKind.Field=>(5f,.62f),
                SettlementGroundKind.Track=>(5f,.7f),
                _=>(12f,.42f)
            };
            float reach=half.Length()+feather;
            var chunks=new List<(int,int)>();
            for(int z=(int)MathF.Floor((center.Y-reach)/ChunkMeters);z<=(int)MathF.Floor((center.Y+reach)/ChunkMeters);z++)
            for(int x=(int)MathF.Floor((center.X-reach)/ChunkMeters);x<=(int)MathF.Floor((center.X+reach)/ChunkMeters);x++)
                chunks.Add((x,z));
            if(chunks.Any(c=>used.GetValueOrDefault(c)>=MaximumSettledRegionsPerChunk))continue;
            foreach(var chunk in chunks)used[chunk]=used.GetValueOrDefault(chunk)+1;
            // A rectangle looks the same after half a turn, and the mask turns the other way round.
            float rotation=-(ground.YawCentidegrees%18000)*MathF.PI/18000;
            yield return new(TerrainMaterialSlot.Dirt,center,half,feather,rotation,strength);
        }
    }
    private const float VergeWidth=16,VergeFeather=14;

    private readonly record struct RoadInterval(long From,long To,Vector2 Start,Vector2 End);
    private static (long X,long Z) Millimeters(Vector2 point)
    {
        if(!float.IsFinite(point.X)||!float.IsFinite(point.Y)||MathF.Abs(point.X)>1_000_000||MathF.Abs(point.Y)>1_000_000)
            throw new ArgumentException("Road coordinates exceed the finite infrastructure extent.");
        return ((long)Math.Round(point.X*1000.0,MidpointRounding.ToEven),(long)Math.Round(point.Y*1000.0,MidpointRounding.ToEven));
    }
    private static Vector2 Point((long X,long Z) point)=>new((float)(point.X/1000.0),(float)(point.Z/1000.0));
    private static long Gcd(long x,long z){while(z!=0){(x,z)=(z,x%z);}return x;}
}
