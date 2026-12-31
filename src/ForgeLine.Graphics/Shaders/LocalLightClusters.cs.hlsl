#include "LocalLightFrame.hlsli"
cbuffer Frame : register(b0) {
    LOCAL_LIGHT_FRAME
    uint4 List;   // address of the first light or mark, bytes from one to the next, address of the clusters, how many there are
};
RWByteAddressBuffer LocalLightBuffer : register(u0);

// One thread per light or mark enters it into every cluster it can reach. PictureClusters.Write does the same.
[numthreads(32, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    uint number = id.x;
    if (number >= List.w) return;
    float4 light = asfloat(LocalLightBuffer.Load4(List.x + number * List.y));
    float3 center = float3(
        dot(float4(light.xyz, 1), float4(LocalLightView[0].x, LocalLightView[1].x, LocalLightView[2].x, LocalLightView[3].x)),
        dot(float4(light.xyz, 1), float4(LocalLightView[0].y, LocalLightView[1].y, LocalLightView[2].y, LocalLightView[3].y)),
        dot(float4(light.xyz, 1), float4(LocalLightView[0].w, LocalLightView[1].w, LocalLightView[2].w, LocalLightView[3].w)));
    float2 stretch = float2(
        length(float3(LocalLightView[0].x, LocalLightView[1].x, LocalLightView[2].x)),
        length(float3(LocalLightView[0].y, LocalLightView[1].y, LocalLightView[2].y)));
    float radius = light.w * 1.002 + 0.01, nearest = 1 / LocalLightSlices.y;
    float low = max(center.z - radius, nearest), high = center.z + radius;
    if (high < low) return;
    int first = clamp((int)floor(log2(low * LocalLightSlices.y) * LocalLightSlices.x), 0, (int)LocalLightClusters.z - 1);
    int last = clamp((int)floor(log2(high * LocalLightSlices.y) * LocalLightSlices.x), 0, (int)LocalLightClusters.z - 1);
    [loop] for (int slice = first; slice <= last; slice++) {
        float2 range = clamp(nearest * exp2(float2(slice, slice + 1) / LocalLightSlices.x), low, high);
        float away = center.z - clamp(center.z, range.x, range.y);
        float2 reach = sqrt(max(radius * radius - away * away, 0)) * stretch;
        float2 left = center.xy - reach, right = center.xy + reach;
        left /= select(left < 0, range.xx, range.yy);
        right /= select(right < 0, range.yy, range.xx);
        float2 size = float2(LocalLightClusters.xy), scale = LocalLightPicture * 0.5;
        int2 low2 = (int2)clamp(floor(float2(left.x * scale.x + 0.5, 0.5 - right.y * scale.y) * size), 0, size - 1);
        int2 high2 = (int2)clamp(floor(float2(right.x * scale.x + 0.5, 0.5 - left.y * scale.y) * size), 0, size - 1);
        [loop] for (int y = low2.y; y <= high2.y; y++)
        [loop] for (int x = low2.x; x <= high2.x; x++) {
            uint address = List.z + ((slice * LocalLightClusters.y + y) * LocalLightClusters.x + x) * (LocalLightWords + 1) * 4;
            LocalLightBuffer.InterlockedOr(address, 1u << (number / 32));
            LocalLightBuffer.InterlockedOr(address + 4 + number / 32 * 4, 1u << (number % 32));
        }
    }
}
