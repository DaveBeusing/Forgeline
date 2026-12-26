struct VertexInput { float4 Position : POSITION; float4 Color : COLOR0; float2 Edge : TEXCOORD0; };
struct VertexOutput { float4 Position : SV_Position; float4 Color : COLOR0; noperspective float Edge : TEXCOORD0; };
VertexOutput VSMain(VertexInput input) {
    VertexOutput output;
    output.Position = input.Position; output.Color = input.Color; output.Edge = input.Edge.x;
    return output;
}
float4 PSMain(VertexOutput input) : SV_Target0 {
    return float4(input.Color.rgb, input.Color.a * (1.0f - smoothstep(0.45f, 1.0f, abs(input.Edge))));
}
