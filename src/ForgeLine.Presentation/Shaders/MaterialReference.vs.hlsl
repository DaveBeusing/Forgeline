#include "MaterialReference.hlsli"
cbuffer Frame:register(b0) {
    float4 Settings,Light,DirectionalAmbient,AmbientExposure;
    float2 GroundTone,Padding; float4 Right,Up,View;
};
Output VSMain(uint id:SV_VertexID) {
    Output o; float2 uv=float2((id<<1)&2,id&2);
    o.Position=float4(uv*float2(2,-2)+float2(-1,1),0,1);
    o.Settings=Settings; o.Light=Light; o.DirectionalAmbient=DirectionalAmbient;
    o.AmbientExposure=AmbientExposure; o.GroundTone=GroundTone;
    o.Right=Right.xyz; o.Up=Up.xyz; o.View=View.xyz; return o;
}
