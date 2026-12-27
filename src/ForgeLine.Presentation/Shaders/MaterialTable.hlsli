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
    float Padding;
};

Texture2D Textures[] : register(t0, space1);
StructuredBuffer<Material> Materials : register(t0, space2);
SamplerState WorldMaterialSampler : register(s0);
SamplerState ClampSampler : register(s1);

// One draw shows objects with different materials, so neighboring pixels may need different textures.
#define VARYING_TEXTURE(index) Textures[NonUniformResourceIndex(index)]
