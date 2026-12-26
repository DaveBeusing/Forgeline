cbuffer ShadowCaster : register(b0) { row_major float4x4 ViewProjection; };
struct Input
{
    float3 Position : POSITION;
#if INSTANCED
    float4 R0 : INSTANCEWORLD0; float4 R1 : INSTANCEWORLD1; float4 R2 : INSTANCEWORLD2; float4 R3 : INSTANCEWORLD3;
#endif
};
float4 VSMain(Input input) : SV_Position
{
    float4 position = float4(input.Position, 1);
#if INSTANCED
    position = mul(position, float4x4(input.R0, input.R1, input.R2, input.R3));
#endif
    return mul(position, ViewProjection);
}
