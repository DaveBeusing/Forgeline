// Moves the vertices of soldiers with their joints. SoldierPoses.cs writes three columns for every joint.
ByteAddressBuffer Joints : register(t0, space4);

float3x4 JointAt(uint number)
{
    uint address = number * 48;
    return float3x4(asfloat(Joints.Load4(address)), asfloat(Joints.Load4(address + 16)), asfloat(Joints.Load4(address + 32)));
}

/// influence: four joints of the squad, then their weights, 8 bits each. The weights add up to 255.
float3x4 PoseAt(uint firstJoint, uint2 influence)
{
    // Most vertices belong to one joint only.
    if ((influence.y & 255) == 255) return JointAt(firstJoint + (influence.x & 255));
    float3x4 pose = 0;
    for (uint shift = 0; shift < 32; shift += 8)
    {
        float weight = (influence.y >> shift & 255) / 255.0f;
        if (weight > 0) pose += JointAt(firstJoint + (influence.x >> shift & 255)) * weight;
    }
    return pose;
}
