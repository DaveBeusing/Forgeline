cbuffer DebugFrame : register(b0)
{
    row_major float4x4 ViewProjection;
};

struct VertexInput
{
    float3 Position : POSITION;
    float4 Color : COLOR0;
};

struct VertexOutput
{
    float4 Position : SV_Position;
    float4 Color : COLOR0;
};

VertexOutput VSMain(VertexInput input)
{
    VertexOutput output;
    output.Position =
        mul(float4(input.Position, 1.0f), ViewProjection);
    output.Color = input.Color;
    return output;
}
