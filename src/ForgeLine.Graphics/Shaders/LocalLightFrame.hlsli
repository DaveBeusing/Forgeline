// The small lights of a frame and the lists that tell which of them can reach a place in the picture.
// The C# side is GraphicsLocalLightFrame. Whoever includes this puts LOCAL_LIGHT_FRAME behind the shadow frame in b1.
#define LOCAL_LIGHT_FRAME \
    row_major float4x4 LocalLightView; /* world to picture */ \
    float4 LocalLightSlices;           /* slices per doubling of the distance, one over the nearest distance, number of lights, 1 with marks */
static const uint3 LocalLightClusters = uint3(32, 16, 16);
// The clusters reach a little beyond the picture, because the center of a cloud may lie outside of it.
static const float LocalLightPicture = 0.9375;
static const uint LocalLightWords = 32;                       // one bit per light
static const uint LocalLightBlockers = 1024 * 32;             // eight counts, then sixteen boxes for each of them
static const uint LocalLightBlockersPerLight = 16;
// Marks on surfaces, see GraphicsSurfaceMarks: 32 bytes, the numbers of the ground textures, and then the marks.
static const uint SurfaceMarkFrame = LocalLightBlockers + 32 + 8 * LocalLightBlockersPerLight * 32;
static const uint SurfaceMarkSide = 64;
static const uint SurfaceMarkGround = SurfaceMarkFrame + 32;
static const uint SurfaceMarks = SurfaceMarkGround + SurfaceMarkSide * SurfaceMarkSide * 4;
static const uint LocalLightLists = SurfaceMarks + 1024 * 48;
static const uint SurfaceMarkLists = LocalLightLists + 32 * 16 * 16 * (LocalLightWords + 1) * 4;
struct LocalLight {
    float3 Position;
    float Radius;
    float3 Color;
    float Shadow;  // zero, or the number of its blockers' list plus the strength of the shadow, at most one
};
