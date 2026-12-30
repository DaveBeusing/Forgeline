Texture2D<float> Atlas:register(t0); SamplerState LinearSampler:register(s0);
float4 PSMain(float4 position:SV_Position,float4 color:COLOR,float2 uv:TEXCOORD):SV_Target0 {
    float field=Atlas.Sample(LinearSampler,uv);
    // Half a screen pixel in units of the field. The field changes by 127/255 over a spread of six texels.
    // Its own derivative is zero in the middle of a thin stroke, which would erase small text.
    float2 size; Atlas.GetDimensions(size.x,size.y);
    float edge=max(length(float2(ddx(uv.x),ddy(uv.y))*size)*(.3536*127/255/6),1.0/255);
    float ink=smoothstep(.5-edge,.5+edge,field);
    float halo=smoothstep(.20-edge,.20+edge,field);
    return float4(ink.xxx,halo*color.a);
}
