// Reads the lights that can reach a place. It follows the constants that hold LOCAL_LIGHT_FRAME, see LocalLightFrame.hlsli.
#ifndef LOCAL_LIGHT_REGISTER
#define LOCAL_LIGHT_REGISTER register(t0, space3)
#endif
ByteAddressBuffer LocalLightBuffer : LOCAL_LIGHT_REGISTER;
struct LocalLightWalk { uint Address, Group, Groups, Bits; };

// Slices: slices per doubling of the distance, one over the nearest distance.
LocalLightWalk FindInCluster(float3 position, float2 slices, uint lists) {
    LocalLightWalk walk = (LocalLightWalk)0;
    float4 place = mul(float4(position, 1), LocalLightView);
    float slice = log2(max(place.w * slices.y, 1e-6)) * slices.x;
    if (slice < 0 || slice >= LocalLightClusters.z) return walk;
    float2 tile = (place.xy / place.w * LocalLightPicture * float2(0.5, -0.5) + 0.5) * LocalLightClusters.xy;
    uint2 inside = (uint2)clamp(tile, 0, float2(LocalLightClusters.xy - 1));
    uint cluster = ((uint)slice * LocalLightClusters.y + inside.y) * LocalLightClusters.x + inside.x;
    walk.Address = lists + cluster * (LocalLightWords + 1) * 4;
    walk.Groups = LocalLightBuffer.Load(walk.Address);
    return walk;
}
bool NextInCluster(inout LocalLightWalk walk, out uint number) {
    number = 0;
    if (walk.Bits == 0) {
        if (walk.Groups == 0) return false;
        walk.Group = firstbitlow(walk.Groups);
        walk.Groups &= walk.Groups - 1;
        walk.Bits = LocalLightBuffer.Load(walk.Address + 4 + walk.Group * 4);
    }
    number = walk.Group * 32 + firstbitlow(walk.Bits);
    walk.Bits &= walk.Bits - 1;
    return true;
}
LocalLightWalk FindLocalLights(float3 position) {
    if (LocalLightSlices.z < 1) return (LocalLightWalk)0;
    return FindInCluster(position, LocalLightSlices.xy, LocalLightLists);
}
bool NextLocalLight(inout LocalLightWalk walk, out LocalLight light) {
    light = (LocalLight)0;
    uint number;
    if (!NextInCluster(walk, number)) return false;
    float4 first = asfloat(LocalLightBuffer.Load4(number * 32)), second = asfloat(LocalLightBuffer.Load4(number * 32 + 16));
    light.Position = first.xyz; light.Radius = first.w;
    light.Color = second.rgb; light.Shadow = second.a;
    return true;
}
// Falls to zero at the radius. Share is the squared distance over the squared radius.
float LocalLightFade(float share) {
    float window = 1 - share * share;
    return window * window / (1 + 16 * share);
}
// Boxes stand in for vehicles and buildings. The longer the way through a box, the darker, so edges are soft.
float LocalLightVisibility(LocalLight light, float3 position) {
    if (light.Shadow <= 0) return 1;
    uint list = (uint)ceil(light.Shadow) - 1;
    float strength = light.Shadow - list, visible = 1;
    uint count = min(LocalLightBuffer.Load(LocalLightBlockers + list * 4), LocalLightBlockersPerLight);
    uint address = LocalLightBlockers + 32 + list * LocalLightBlockersPerLight * 32;
    float3 way = light.Position - position;
    float distance = length(way);
    [loop] for (uint i = 0; i < count; i++) {
        float4 middle = asfloat(LocalLightBuffer.Load4(address + i * 32));     // center, half height
        float4 sides = asfloat(LocalLightBuffer.Load4(address + i * 32 + 16)); // direction of the first side, half sides
        float3 from = position - middle.xyz;
        from = float3(dot(from.xz, sides.xy), from.y, dot(from.xz, float2(-sides.y, sides.x)));
        float3 extent = float3(sides.z, middle.w, sides.w);
        // A surface that belongs to the box itself is lit or not by the direction it faces.
        if (all(abs(from) < extent + 0.3)) continue;
        float3 along = float3(dot(way.xz, sides.xy), way.y, dot(way.xz, float2(-sides.y, sides.x)));
        along = select(abs(along) < 1e-4, 1e-4, along);
        float3 a = (-extent - from) / along, b = (extent - from) / along;
        float3 enter = min(a, b), leave = max(a, b);
        float inside = min(min(leave.x, leave.y), min(leave.z, 1)) - max(max(enter.x, enter.y), max(enter.z, 0));
        visible *= 1 - saturate(inside * distance / 0.6);
    }
    return lerp(1, visible, strength);
}
