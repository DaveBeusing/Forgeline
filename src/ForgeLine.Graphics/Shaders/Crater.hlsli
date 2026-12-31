// The shapes of craters. The game paints them into the ground textures the same way, see GroundMarkPainter.cs.
float Hash(float2 cell) { return frac(sin(dot(cell, float2(127.1,311.7))) * 43758.5453); }
float Billow(float2 p) {
    float2 cell = floor(p), part = frac(p); part = part * part * (3 - 2 * part);
    return lerp(lerp(Hash(cell), Hash(cell + float2(1,0)), part.x),
        lerp(Hash(cell + float2(0,1)), Hash(cell + float2(1,1)), part.x), part.y);
}
// Eight shapes of craters: how high the wall is, how deep the bowl, how long the outline, and how many rays of earth fly how far.
static const float4 CraterShapes[8] = {
    float4(.30, .50, 1.00, 0), float4(.24, .42, 1.28, 5), float4(.34, .58, .92, 9), float4(.16, .30, 1.10, 0),
    float4(.28, .52, 1.04, 13), float4(.22, .46, 1.18, 3), float4(.38, .44, .96, 7), float4(.20, .56, 1.08, 11)
};
struct CraterLook { int Variant; float Wet, Apart; };
CraterLook ReadCrater(float packed) {
    uint value = (uint)(packed + .5);
    CraterLook result;
    result.Variant = value & 7; result.Wet = ((value >> 3) & 7) / 7.0; result.Apart = (value >> 6) / 32.0;
    return result;
}
float CraterHeight(float r, float4 shape) {
    float rim = (r - .66) / .13;
    return shape.x * exp(-rim * rim) - shape.y * (1 - smoothstep(.05, .62, r));
}
// Distance from the middle in shares of the radius. Two bowls flow into each other.
float CraterDistance(float2 at, CraterLook look, float4 shape, float2 seed) {
    float bowl = (1 - look.Apart) / 1.5;
    float2 first = (at - float2(look.Apart, 0)) / bowl, second = (at + float2(look.Apart, 0)) / bowl;
    float r = length(first * float2(1, shape.z));
    if (look.Apart > 0) {
        float other = length(second * float2(shape.z, 1)), share = saturate(.5 + .5 * (other - r) / .3);
        r = lerp(other, r, share) - .3 * share * (1 - share);
    }
    return r * (.82 + .36 * Billow(at * 3.9 + seed));
}
