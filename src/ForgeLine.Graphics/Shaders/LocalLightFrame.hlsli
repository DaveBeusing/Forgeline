// The small lights of a frame and the lists that tell which of them can reach a place in the picture.
// The C# side is GraphicsLocalLightFrame. Whoever includes this puts LOCAL_LIGHT_FRAME behind the shadow frame in b1.
#define LOCAL_LIGHT_FRAME \
    row_major float4x4 LocalLightView; /* world to picture */ \
    float4 LocalLightSlices;           /* slices per doubling of the distance, one over the nearest distance, number of lights */
static const uint3 LocalLightClusters = uint3(32, 16, 16);
// The clusters reach a little beyond the picture, because the center of a cloud may lie outside of it.
static const float LocalLightPicture = 0.9375;
static const uint LocalLightWords = 32;                       // one bit per light
static const uint LocalLightBlockers = 1024 * 32;             // eight counts, then sixteen boxes for each of them
static const uint LocalLightBlockersPerLight = 16;
static const uint LocalLightLists = LocalLightBlockers + 32 + 8 * LocalLightBlockersPerLight * 32;
struct LocalLight {
    float3 Position;
    float Radius;
    float3 Color;
    float Shadow;  // zero, or the number of its blockers' list plus the strength of the shadow, at most one
};
