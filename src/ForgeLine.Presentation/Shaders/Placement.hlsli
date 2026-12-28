// Places in the world and how the wind bends a plant. The including shader provides the values ViewDepth and ViewScale.
struct Placement
{
    float3 X, Y, Z, Origin;
};

float3 Turn(Placement placement, float3 direction)
{
    return direction.x * placement.X + direction.y * placement.Y + direction.z * placement.Z;
}

Placement Combine(Placement inner, Placement outer)
{
    Placement result;
    result.X = Turn(outer, inner.X);
    result.Y = Turn(outer, inner.Y);
    result.Z = Turn(outer, inner.Z);
    result.Origin = Turn(outer, inner.Origin) + outer.Origin;
    return result;
}

// Bends around the foot of the plant. Small plants on the screen stand still.
Placement Sway(Placement plant, float3 sway, float2 wind)
{
    float depth = -(dot(plant.Origin, ViewDepth.xyz) + ViewDepth.w);
    float fade = depth > sway.z ? saturate((sway.z * ViewScale / depth - 18) / 54) : 1;
    float angle = fade * fade * (3 - 2 * fade) * dot(sway.xy, wind);
    // Never more than a few hundredths, where these are exact.
    float s = angle * (1 - angle * angle / 6), c = 1 - angle * angle / 2 * (1 - angle * angle / 12);
    const float3 axis = float3(0.857492925712544, 0, 0.514495755427526);
    Placement bend;
    bend.X = float3(axis.x * axis.x + c * (1 - axis.x * axis.x), s * axis.z, axis.x * axis.z * (1 - c));
    bend.Y = float3(-s * axis.z, c, s * axis.x);
    bend.Z = float3(axis.x * axis.z * (1 - c), -s * axis.x, axis.z * axis.z + c * (1 - axis.z * axis.z));
    bend.Origin = 0;
    return Combine(bend, plant);
}
