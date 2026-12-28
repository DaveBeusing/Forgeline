#ifdef FOLIAGE
#include "FoliageCoverage.hlsli"
Texture2D BaseColorTexture : register(t0);
SamplerState WorldMaterialSampler : register(s0);
void PSMain(float4 position : SV_Position, float2 uv : TEXCOORD0)
{
    clip(FoliageCoverage(BaseColorTexture.Sample(WorldMaterialSampler, uv).a, uv) - 0.5);
}
#else
void PSMain() {}
#endif
