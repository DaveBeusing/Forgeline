// All materials and all textures. The numbers come from IGraphicsMaterial.Index and IGraphicsTexture.TableIndex.
struct Material
{
    uint BaseColor;
    uint Normal;
    uint Orm;
    uint Emissive;
    float2 UvScale;
    float Roughness;
    float Metallic;
    float EmissiveStrength;
    float2 UvOffset;
    uint Look;  // highest bit: see TeamShare, the others: number of the texture that names the fine surfaces plus one, or zero
};

// 1: the alpha of the base color is the share of the own color, the rest takes the color of the team.
float TeamShare(Material material) { return material.Look >> 31; }

Texture2D Textures[] : register(t0, space1);
StructuredBuffer<Material> Materials : register(t0, space2);
SamplerState WorldMaterialSampler : register(s0);
SamplerState ClampSampler : register(s1);

// One draw shows objects with different materials, so neighboring pixels may need different textures.
#define VARYING_TEXTURE(index) Textures[NonUniformResourceIndex(index)]
