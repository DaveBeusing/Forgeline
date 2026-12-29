// While an object changes its detail level, two levels share its pixels. The one that comes has 2 plus its share as its
// opacity, the one that goes the negative share of the other. An object that fades as a whole counts like one that comes.
static const float CoverageThresholds[16] = {
    0.03125f, 0.53125f, 0.15625f, 0.65625f,
    0.78125f, 0.28125f, 0.90625f, 0.40625f,
    0.21875f, 0.71875f, 0.09375f, 0.59375f,
    0.96875f, 0.46875f, 0.84375f, 0.34375f
};

// Removes the pixels of the other level and returns the opacity of the rest.
float FadeLevel(float opacity, float2 position)
{
    if (opacity >= 0 && opacity <= 1) return opacity;
    uint2 pixel = (uint2(position) + uint2(2, 1)) & 3;
    float threshold = CoverageThresholds[pixel.y * 4 + pixel.x];
    clip(opacity > 1 ? opacity - 2 - threshold : threshold + opacity);
    return 1;
}
