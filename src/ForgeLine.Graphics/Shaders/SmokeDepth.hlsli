// Which depth of the scene a pixel of the smoke at half resolution stands for. Neighbors take turns between the nearest and
// the farthest of their four pixels, so both sides of an edge have smoke that fits them. The scene depth is reversed.
float SmokeDepth(Texture2D<float> depths, int2 pixel, int2 size) {
    int2 corner = pixel * 2, last = size - 1;
    float a = DepthInside(depths, min(corner, last), size), b = DepthInside(depths, min(corner + int2(1, 0), last), size);
    float c = DepthInside(depths, min(corner + int2(0, 1), last), size), d = DepthInside(depths, min(corner + 1, last), size);
    return ((pixel.x ^ pixel.y) & 1) != 0 ? max(max(a, b), max(c, d)) : min(min(a, b), min(c, d));
}
