Texture2D Image:register(t0);
SamplerState LinearClamp:register(s1);
struct I{float4 P:SV_Position;float2 UV:TEXCOORD0;};
float4 PSMain(I i):SV_Target0
{
    float3 c=Image.Sample(LinearClamp,i.UV).rgb;
    float edge=smoothstep(0,.2,i.UV.y)*smoothstep(0,.12,1-i.UV.y);
    return float4(c*lerp(.18,.94,edge),1);
}
