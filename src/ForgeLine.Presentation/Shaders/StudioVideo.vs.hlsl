struct V{float2 P:POSITION;float2 UV:TEXCOORD0;float4 C:COLOR0;};
struct O{float4 P:SV_Position;float2 UV:TEXCOORD0;float4 C:COLOR0;};
O VSMain(V v)
{
    O o;
    o.P=float4(v.P,0,1);
    o.UV=v.UV;
    o.C=v.C;
    return o;
}
