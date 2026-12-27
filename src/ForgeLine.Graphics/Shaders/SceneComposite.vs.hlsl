#include "SceneComposite.hlsli"
cbuffer Constants : register(b0) {
    float4 Settings; float4 R0; float4 R1; float4 R2; float4 R3;
    float4 Camera; float4 ColorDensity; float4 Fog; float4 Grade; float4 Post;
    float4 ShadowLook; float4 HighlightLook;
};
Output VSMain(uint id : SV_VertexID) {
    Output o; float2 uv = float2((id << 1) & 2, id & 2);
    o.Position = float4(uv * float2(2,-2) + float2(-1,1), 0, 1);
    o.Settings=Settings; o.R0=R0; o.R1=R1; o.R2=R2; o.R3=R3;
    o.Camera=Camera; o.ColorDensity=ColorDensity; o.Fog=Fog; o.Grade=Grade; o.Post=Post;
    o.ShadowLook=ShadowLook; o.HighlightLook=HighlightLook; return o;
}
