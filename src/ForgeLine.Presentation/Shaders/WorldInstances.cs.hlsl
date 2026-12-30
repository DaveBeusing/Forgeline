// Works out where every listed part stands at this moment and writes it the way the vertex shaders read it.
cbuffer Constants : register(b0)
{
    uint RowCount;
    // Between the last two ticks, from 0 to 1.
    float Moment;
    // The wind of this moment. Every plant takes both by its own share.
    float2 Wind;
    // Distance along the view of the main camera, and the size of one meter at one meter distance.
    float4 ViewDepth;
    float ViewScale;
};

ByteAddressBuffer Objects : register(t0);
ByteAddressBuffer Parts : register(t1);
ByteAddressBuffer List : register(t2);
ByteAddressBuffer Copies : register(t3);
RWByteAddressBuffer Rows : register(u0);
#if KEEPS_PLACES
RWByteAddressBuffer Places : register(u1);
#endif

static const uint PartBytes = 80, RowBytes = 112, PlaceBytes = 48;
static const uint CopyFlag = 0x80000000, NoObject = 0xFFFFFFFF;

#include "WorldPlacement.hlsli"

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= RowCount) return;
    uint entry = List.Load(id.x * 4), row = id.x * RowBytes;
    if (entry & CopyFlag)
    {
        uint source = (entry & ~CopyFlag) * RowBytes;
        for (uint offset = 0; offset < RowBytes; offset += 16) Rows.Store4(row + offset, Copies.Load4(source + offset));
        return;
    }

    uint address = entry * PartBytes;
    float4 a = asfloat(Parts.Load4(address)), b = asfloat(Parts.Load4(address + 16)), c = asfloat(Parts.Load4(address + 32));
    uint4 color = Parts.Load4(address + 48), rest = Parts.Load4(address + 64);
    Placement placement;
    placement.X = a.xyz;
    placement.Y = float3(a.w, b.xy);
    placement.Z = float3(b.zw, c.x);
    placement.Origin = c.yzw;
    float height = 0;
    if (rest.z != NoObject)
    {
        Placement whole = PlaceObject(rest.z);
        height = length(whole.Y);
        placement = Combine(placement, whole);
    }

    Rows.Store4(row, asuint(float4(placement.X, 0)));
    Rows.Store4(row + 16, asuint(float4(placement.Y, 0)));
    Rows.Store4(row + 32, asuint(float4(placement.Z, 0)));
    Rows.Store4(row + 48, asuint(float4(placement.Origin, 1)));
    Rows.Store4(row + 64, color);
    Rows.Store4(row + 80, uint4(rest.x, 0, 0, 0));
    Rows.Store4(row + 96, LightOf(uint(asfloat(rest.w)), height, rest.y));
#if KEEPS_PLACES
    uint place = entry * PlaceBytes;
    Places.Store4(place, asuint(float4(placement.X, placement.Y.x)));
    Places.Store4(place + 16, asuint(float4(placement.Y.yz, placement.Z.xy)));
    Places.Store4(place + 32, asuint(float4(placement.Z.z, placement.Origin)));
#endif
}
