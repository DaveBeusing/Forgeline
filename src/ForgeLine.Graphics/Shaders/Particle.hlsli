struct Output {
    float4 Position : SV_Position; float2 Uv : TEXCOORD0;
    nointerpolation float4 Color : COLOR0;
    nointerpolation float4 Shape : TEXCOORD1;
    nointerpolation float4 DepthSettings : TEXCOORD2;
    nointerpolation float4 OutputSettings : TEXCOORD3;
    nointerpolation float4 Light : TEXCOORD4; // to the light, seen from the picture; first frame of a sheet picture
    float2 Picture : TEXCOORD5;
    float3 WorldPosition : TEXCOORD6;
};
// A particle that plays the picture sheet carries its frames in the kind: see ParticlePicture.
static const float SheetKind = 16;
struct Picture { float First, Count; bool Lies, Stands; };
Picture ReadPicture(float kind) {
    uint value = (uint)(kind - SheetKind + .5);
    Picture result;
    result.First = value & 255; result.Count = (value >> 8) & 63;
    result.Lies = (value >> 14) & 1; result.Stands = (value >> 15) & 1;
    return result;
}
