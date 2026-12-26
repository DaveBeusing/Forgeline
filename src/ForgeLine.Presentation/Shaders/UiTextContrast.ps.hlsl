Texture2D<float> Atlas:register(t0); SamplerState LinearSampler:register(s0);
float4 PSMain(float4 position:SV_Position,float4 color:COLOR,float2 uv:TEXCOORD):SV_Target0 {
    float field=Atlas.Sample(LinearSampler,uv);
    float edge=max(fwidth(field)*.5,1.0/255);
    float ink=smoothstep(.5-edge,.5+edge,field);
    float halo=smoothstep(.20-edge,.20+edge,field);
    return float4(ink.xxx,halo*color.a);
}
