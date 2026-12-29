// The scene at half its size, for everything that mirrors it.
Texture2D<float4> Scene : register(t0);
SamplerState Smooth : register(s1);
cbuffer Constants : register(b0) { float4 Texel; };
struct Copy { float4 Position : SV_Position; nointerpolation float2 Texel : TEXCOORD0; };

Copy VSMain(uint id : SV_VertexID) {
    Copy o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.Position = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
    o.Texel = Texel.xy;
    return o;
}

float4 PSMain(Copy input) : SV_Target0 {
    // The middle of four pixels. A single glint must not turn into a bright spot in the water.
    float3 color = Scene.SampleLevel(Smooth, floor(input.Position.xy) * 2 * input.Texel + input.Texel, 0).rgb;
    return float4(clamp(color, 0, 6), 1);
}
