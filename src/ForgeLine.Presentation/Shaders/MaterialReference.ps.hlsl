#include "NoShadow.hlsli"
#include "PbrLighting.hlsli"
#include "MaterialReference.hlsli"
// Surfaces and Metals come from MaterialReferenceRenderer.Materials.
float4 PSMain(Output input):SV_Target {
    float2 grid=input.Position.xy/input.Settings.xy*float2(5,3);
    int column=min(4,(int)floor(grid.x)), row=min(2,(int)floor(grid.y));
    float2 uv=frac(grid)*2-1; uv.y=-uv.y;
    uv.x*=input.Settings.x*3/(input.Settings.y*5);
    uv/=0.8*input.Settings.z;
    // Form normals and derivatives for the entire quad before a coverage return.
    float3 n=uv.x*input.Right+uv.y*input.Up+sqrt(max(0,1-dot(uv,uv)))*input.View;
    float roughness=saturate(Surfaces[column].w*(row==0 ? .5:row==1 ? 1:1.5));
    float3 color=ApplySceneLighting(Surfaces[column].rgb,n,1,roughness,Metals[column],0,
        input.Light,input.DirectionalAmbient,input.AmbientExposure,input.GroundTone,n,input.View);
    if(dot(uv,uv)>=1) {
    #if LINEAR_SCENE
        return float4(.08,.1,.12,-2);
    #else
        return float4(.08,.1,.12,1);
    #endif
    }
    return float4(color,1);
}
