// Halves a depth picture. Each new pixel keeps the farthest of the pixels it covers, so nothing hidden is taken for visible.
cbuffer Constants : register(b0)
{
    uint2 SourceSize;
    uint2 TargetSize;
    uint FarthestIsSmallest;
};

Texture2D<float> Source : register(t0, space1);
RWTexture2D<float> Target : register(u0, space1);

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= TargetSize)) return;
    // With an odd size the last pixel covers three source pixels, and none may be left out.
    uint2 first = id.xy * 2;
    uint2 last = min(first + 1 + select(id.xy + 1 == TargetSize, SourceSize & 1, 0), SourceSize - 1);
    float farthest = Source.Load(uint3(first, 0));
    for (uint y = first.y; y <= last.y; y++)
        for (uint x = first.x; x <= last.x; x++)
        {
            float depth = Source.Load(uint3(x, y, 0));
            farthest = FarthestIsSmallest != 0 ? min(farthest, depth) : max(farthest, depth);
        }
    Target[id.xy] = farthest;
}
