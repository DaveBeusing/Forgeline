struct I{float2 P:POSITION;float4 C:COLOR;float2 U:TEXCOORD;};
struct O{float4 P:SV_Position;float4 C:COLOR;float2 U:TEXCOORD;};
O VSMain(I i)
{
    O o;
    o.P=float4(i.P,0,1);
    o.C=i.C;
    o.U=i.U;
    return o;
}
