#define RIPPLES 8

struct WaterVertex
{
    float4 Position : SV_Position;
    float4 World : TEXCOORD0;
    float4 Flow : TEXCOORD1;
    float3 View : TEXCOORD2;
    nointerpolation float4 Light : TEXCOORD3;
    nointerpolation float4 DirectionalAmbient : TEXCOORD4;
    nointerpolation float4 AmbientExposure : TEXCOORD5;
    nointerpolation float4 GroundToneRange : TEXCOORD6;
    nointerpolation float4 Drift : TEXCOORD7;
    nointerpolation float4 Color : TEXCOORD8;
    nointerpolation float4 Ripples[RIPPLES] : TEXCOORD9;
#if SCENE_REFLECTIONS
    nointerpolation float4 CameraX : TEXCOORD17;
    nointerpolation float4 CameraY : TEXCOORD18;
    nointerpolation float4 CameraW : TEXCOORD19;
#endif
};
