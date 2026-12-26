float4 PSMain(float4 position : SV_Position, nointerpolation float4 color : COLOR0) : SV_Target0
{
    return float4(color.rgb, LINEAR_SCENE ? -1.0f : 1.0f);
}
