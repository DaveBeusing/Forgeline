// Video pixels are already display-referred: do not apply an additional sRGB decode.
Texture2D Image:register(t0);
SamplerState LinearClamp:register(s1);
struct I{float4 P:SV_Position;float2 UV:TEXCOORD0;float4 C:COLOR0;};
float4 PSMain(I i):SV_Target0
{
    return float4(Image.Sample(LinearClamp,i.UV).rgb*i.C.a,1);
}
