Texture2D<float4> Page:register(t0);
SamplerState LinearClamp:register(s1);
float4 PSMain(float4 p:SV_Position,float4 c:COLOR,float2 u:TEXCOORD):SV_Target0
{
    return Page.Sample(LinearClamp,u)*c;
}
