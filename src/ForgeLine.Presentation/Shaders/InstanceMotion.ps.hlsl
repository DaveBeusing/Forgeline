struct Input { float4 Position : SV_Position; float3 Now : TEXCOORD0; float3 Earlier : TEXCOORD1; };
// From here to where this point was in the picture before, in shares of the picture.
float2 PSMain(Input input) : SV_Target0
{
    return (input.Earlier.xy / max(input.Earlier.z, 0.001f) - input.Now.xy / input.Now.z) * float2(0.5f, -0.5f);
}
