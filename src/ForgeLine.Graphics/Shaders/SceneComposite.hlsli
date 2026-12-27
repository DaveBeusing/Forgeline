struct Output {
    float4 Position : SV_Position;
    nointerpolation float4 Settings : TEXCOORD0;
    nointerpolation float4 R0 : TEXCOORD1;
    nointerpolation float4 R1 : TEXCOORD2;
    nointerpolation float4 R2 : TEXCOORD3;
    nointerpolation float4 R3 : TEXCOORD4;
    nointerpolation float4 Camera : TEXCOORD5;
    nointerpolation float4 ColorDensity : TEXCOORD6;
    nointerpolation float4 Fog : TEXCOORD7;
    nointerpolation float4 Grade : TEXCOORD8;
    nointerpolation float4 Post : TEXCOORD9;
    nointerpolation float4 ShadowLook : TEXCOORD10;
    nointerpolation float4 HighlightLook : TEXCOORD11;
};
