// Where an object of the world table stands at one moment. The including shader provides the buffer Objects and the
// values Moment, Wind, ViewDepth and ViewScale.
static const uint ObjectBytes = 96;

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

// Angles stay out of this: the sine of a graphics card is too coarse for the small turns between two ticks.
// The series follows D. Eberly, "A Fast and Accurate Algorithm for Computing SLERP".
float4 TurnBetween(float4 from, float4 to, float t)
{
    static const float U[8] = { 1.0 / 3, 1.0 / 10, 1.0 / 21, 1.0 / 36, 1.0 / 55, 1.0 / 78, 1.0 / 105, 1.85298109240830 / 136 };
    static const float V[8] = { 1.0 / 3, 2.0 / 5, 3.0 / 7, 4.0 / 9, 5.0 / 11, 6.0 / 13, 7.0 / 15, 1.85298109240830 * 8 / 17 };
    float cosine = dot(from, to);
    float side = cosine < 0 ? -1 : 1;
    float below = min(cosine * side - 1, 0);
    // What stands still gives the same bits at every moment.
    if (all(from == to)) return from;
    float rest = 1 - t, toShare = 1, fromShare = 1;
    for (int i = 7; i >= 0; i--)
    {
        toShare = 1 + toShare * (U[i] * t * t - V[i]) * below;
        fromShare = 1 + fromShare * (U[i] * rest * rest - V[i]) * below;
    }
    return normalize(from * (rest * fromShare) + to * (side * t * toShare));
}

Placement Place(float3 position, float4 q, float3 scale)
{
    float3 square = q.xyz * q.xyz;
    float xy = q.x * q.y, wz = q.z * q.w, xz = q.z * q.x, wy = q.y * q.w, yz = q.y * q.z, wx = q.x * q.w;
    Placement result;
    result.X = scale.x * float3(1 - 2 * (square.y + square.z), 2 * (xy + wz), 2 * (xz - wy));
    result.Y = scale.y * float3(2 * (xy - wz), 1 - 2 * (square.z + square.x), 2 * (yz + wx));
    result.Z = scale.z * float3(2 * (xz + wy), 2 * (yz - wx), 1 - 2 * (square.y + square.x));
    result.Origin = position;
    return result;
}

// Bends around the foot of the plant. Small plants on the screen stand still.
Placement Sway(Placement plant, float3 sway)
{
    float depth = -(dot(plant.Origin, ViewDepth.xyz) + ViewDepth.w);
    float fade = depth > sway.z ? saturate((sway.z * ViewScale / depth - 18) / 54) : 1;
    float angle = fade * fade * (3 - 2 * fade) * dot(sway.xy, Wind);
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

Placement PlaceObject(uint slot)
{
    uint address = slot * ObjectBytes;
    float4 a = asfloat(Objects.Load4(address)), b = asfloat(Objects.Load4(address + 16));
    float4 c = asfloat(Objects.Load4(address + 32)), d = asfloat(Objects.Load4(address + 48));
    float4 e = asfloat(Objects.Load4(address + 64)), f = asfloat(Objects.Load4(address + 80));
    float3 firstPosition = a.xyz, secondPosition = c.xyz;
    float4 firstTurn = float4(a.w, b.xyz), secondTurn = float4(c.w, d.xyz);
    float3 firstScale = float3(d.w, e.xy), secondScale = float3(e.zw, f.x);
    // The halves take turns in holding the newer tick.
    bool newerIsSecond = asuint(b.w) != 0;
    float t = newerIsSecond ? Moment : 1 - Moment;
    Placement result = Place(firstPosition + (secondPosition - firstPosition) * t, TurnBetween(firstTurn, secondTurn, t),
        firstScale + (secondScale - firstScale) * t);
    if (f.w > 0) result = Sway(result, f.yzw);
    return result;
}
