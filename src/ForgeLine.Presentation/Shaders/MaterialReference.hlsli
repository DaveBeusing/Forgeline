struct Output {
    float4 Position:SV_Position;
    nointerpolation float4 Settings:TEXCOORD0;
    nointerpolation float4 Light:TEXCOORD1;
    nointerpolation float4 DirectionalAmbient:TEXCOORD2;
    nointerpolation float4 AmbientExposure:TEXCOORD3;
    nointerpolation float2 GroundTone:TEXCOORD4;
    nointerpolation float3 Right:TEXCOORD5;
    nointerpolation float3 Up:TEXCOORD6;
    nointerpolation float3 View:TEXCOORD7;
};
