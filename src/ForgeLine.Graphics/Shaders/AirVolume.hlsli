// The air in front of the camera as a coarse volume. Its slices lie next to each other in one texture and get thicker with
// the distance. The C# side is D3D12AirLight.cs.
float AirSlice(float distance, float nearest, float slicesPerDoubling) { return log2(max(distance, 1e-3) / nearest) * slicesPerDoubling; }
float2 AirTile(int slice, int columns) { return float2(slice % columns, slice / columns); }
// Slice counts from the middle of the first one. Size holds width, height, slices and slices per row.
float4 ReadAir(Texture2D<float4> air, SamplerState smooth, float2 place, float slice, uint4 size) {
    // Filtering must not reach into the slice beside it.
    float2 inside = clamp(place * size.xy, .5, size.xy - .5);
    slice = clamp(slice, 0, size.z - 1);
    int before = (int)slice, after = min(before + 1, (int)size.z - 1);
    float2 whole = size.xy * float2(size.w, (size.z + size.w - 1) / size.w);
    return lerp(air.SampleLevel(smooth, (AirTile(before, size.w) * size.xy + inside) / whole, 0),
        air.SampleLevel(smooth, (AirTile(after, size.w) * size.xy + inside) / whole, 0), slice - before);
}
