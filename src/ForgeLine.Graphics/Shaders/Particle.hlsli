struct Output {
    float4 Position : SV_Position; float2 Uv : TEXCOORD0;
    nointerpolation float4 Color : COLOR0;
    nointerpolation float4 Shape : TEXCOORD1;
    nointerpolation float4 DepthSettings : TEXCOORD2;
    nointerpolation float4 OutputSettings : TEXCOORD3;
};
