// Scene depth is one at the near plane and zero far away. The C# side is in GraphicsDepth.cs.
bool ShowsNothing(float depth) { return depth <= 0; }
// The shift of temporal antialiasing may leave the outermost pixels without depth. Their inner neighbors stand in for them.
float DepthInside(Texture2D<float> depths, int2 pixel, int2 size) {
    float depth = depths.Load(int3(pixel, 0));
    if (ShowsNothing(depth) && (any(pixel == 0) || any(pixel == size - 1)))
        depth = depths.Load(int3(clamp(pixel, 1, size - 2), 0));
    return depth;
}
// Distance along the view direction in meters. Range holds -M33 and M43 of the projection.
float ViewDistance(float depth, float2 range) { return range.y / (depth - range.x); }
