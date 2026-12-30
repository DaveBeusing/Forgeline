#include "Depth.hlsli"
struct Output {
    float4 Position : SV_Position;
    nointerpolation float4 Projection : TEXCOORD0; // horizontal and vertical scale, depth range
    nointerpolation float4 Search : TEXCOORD1;     // radius in meters, radius in pixels at one meter distance, size of the scene
#if CONTACT
    nointerpolation float3 ToLight : TEXCOORD2;    // right, up and away from the camera, or zero
#endif
};
