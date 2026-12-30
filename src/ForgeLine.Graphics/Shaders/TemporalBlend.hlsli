#include "Depth.hlsli"
struct Output {
    float4 Position : SV_Position;
    // Clip position of this picture to the one before.
    nointerpolation float4 R0 : TEXCOORD0;
    nointerpolation float4 R1 : TEXCOORD1;
    nointerpolation float4 R2 : TEXCOORD2;
    nointerpolation float4 R3 : TEXCOORD3;
    nointerpolation float4 Size : TEXCOORD4;  // size in pixels, shift of this picture in pixels
    nointerpolation float4 Blend : TEXCOORD5; // share of the new picture, one if there is an older one, depth range
#if ENLARGE
    nointerpolation float4 Window : TEXCOORD6; // size of the finished picture, its pixels per pixel of the scene
#endif
};
