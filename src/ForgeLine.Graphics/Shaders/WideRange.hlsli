// Light above the white of an ordinary display.
#if WIDE
static const float WideKnee = 1;
// How much brighter than the ordinary picture a place may be. Below the knee both are the same.
// Above it the curve goes on with the same slope and bends towards the brightest light of the display.
float WideGain(float3 value, float curved, float peak) {
    float light = max(value.r, max(value.g, value.b));
    if (light <= WideKnee) return 1;
    float start = 1, slope = 1, ordinary = 1;
    if (curved >= .5) {
        start = .80380; slope = .21179;
        ordinary = saturate((light * (2.51 * light + .03)) / (light * (2.43 * light + .59) + .14));
    }
    float over = slope * (light - WideKnee), room = max(peak - start, .0001);
    return max(1, (start + over * room / (over + room)) / ordinary);
}
#endif
