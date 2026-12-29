#include "Brightness.hlsli"
// Reference is the brightness that needs no change, in stops. Step is the share of the way that this frame goes.
cbuffer Constants : register(b0) { float Reference; float Darker; float Brighter; float Step; };
RWStructuredBuffer<uint> Bins : register(u0);
// The change of exposure in stops, the measured brightness in stops, and whether there was a frame before.
RWStructuredBuffer<float> Eye : register(u1);

[numthreads(1, 1, 1)]
void CSMain() {
    uint total = 0, i;
    for (i = 0; i < BinCount; i++) total += Bins[i];
    // The darkest and the brightest places do not count. A few fires must not darken the whole picture.
    float low = total * .05, high = total * .8, passed = 0, sum = 0, weight = 0;
    for (i = 0; i < BinCount; i++) {
        float count = Bins[i], share = max(0, min(passed + count, high) - max(passed, low));
        sum += share * (DarkestStop + i * StopsPerBin); weight += share;
        passed += count;
        Bins[i] = 0;
    }
    if (weight <= 0) return;
    float measured = sum / weight, target = clamp((Reference - measured) * .5, -Darker, Brighter);
    Eye[0] = Eye[2] > 0 ? lerp(Eye[0], target, Step) : target;
    Eye[1] = measured;
    Eye[2] = 1;
}
