cbuffer Frame : register(b0) { row_major float4x4 ViewProjection; };
struct VertexInput { float3 Position : POSITION; float4 Color : COLOR0; float2 Stripe : TEXCOORD0; };
struct VertexOutput { float4 Position : SV_Position; float4 Color : COLOR0; float2 Stripe : TEXCOORD0; };
VertexOutput VSMain(VertexInput input) {
    VertexOutput output;
    output.Position = mul(float4(input.Position, 1.0f), ViewProjection);
    output.Color = input.Color;
    output.Stripe = input.Stripe;
    return output;
}
float4 PSMain(VertexOutput input) : SV_Target0 {
    float wave = abs(frac(input.Stripe.x) - 0.5f) * 4.0f - 1.0f;
    float width = max(fwidth(input.Stripe.x) * 4.0f, 0.001f);
    float stripe = lerp(0.25f, 1.0f, smoothstep(-width, width, wave));
    return float4(input.Color.rgb, input.Color.a * lerp(1.0f, stripe, input.Stripe.y));
}
