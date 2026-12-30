// Plain arithmetic whose amount is known. Every step depends on the one before, so nothing of it can be left out.
cbuffer Constants : register(b0) { uint Rounds; };
RWStructuredBuffer<uint> Result : register(u0);

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    float4 a = float4(id.xy, id.x ^ id.y, 1) * .001, b = a.wzyx + .25;
    [loop] for (uint i = 0; i < Rounds; i++) {
        a = mad(a, b, .3); b = mad(b, -a, .7);
        a = mad(a, b, .2); b = mad(b, -a, .6);
    }
    // Practically never true, but the compiler cannot know that.
    if (dot(a, b) == 12345.678) Result[0] = id.x;
}
