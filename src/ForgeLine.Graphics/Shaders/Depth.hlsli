// Scene depth is one at the near plane and zero far away. The C# side is in GraphicsDepth.cs.
bool ShowsNothing(float depth) { return depth <= 0; }
// Distance along the view direction in meters. Range holds -M33 and M43 of the projection.
float ViewDistance(float depth, float2 range) { return range.y / (depth - range.x); }
