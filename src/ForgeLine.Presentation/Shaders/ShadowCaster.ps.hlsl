#ifdef FOLIAGE
#include "FoliageCoverage.hlsli"
Texture2D BaseColorTexture : register(t0);
SamplerState WorldMaterialSampler : register(s0);
void PSMain(float4 position : SV_Position, float2 uv : TEXCOORD0)
{
#ifdef VIEWS
    clip(BaseColorTexture.Sample(WorldMaterialSampler, uv).a - 0.5);
#else
    clip(FoliageCoverage(BaseColorTexture.Sample(WorldMaterialSampler, uv).a, uv) - 0.5);
#endif
}
#else
void PSMain() {}
#endif
