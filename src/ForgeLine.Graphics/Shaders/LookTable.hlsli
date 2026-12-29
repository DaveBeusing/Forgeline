// All colors of the scene and what the picture shows for them. The table is a strip of blue slices.
static const float TableSize = 32, TableScale = 40, TableBrightest = 24;
float3 TablePlace(float3 value) { return saturate(log2(1 + max(value, 0) * TableScale) / log2(1 + TableBrightest * TableScale)); }
float3 TableValue(float3 place) { return (exp2(place * log2(1 + TableBrightest * TableScale)) - 1) / TableScale; }
float3 LookUp(Texture2D<float4> colors, SamplerState filtered, float3 value) {
    float3 place = TablePlace(value) * (TableSize - 1);
    float slice = min(floor(place.z), TableSize - 2);
    float2 inside = float2((place.x + .5) / (TableSize * TableSize), (place.y + .5) / TableSize);
    return lerp(colors.SampleLevel(filtered, inside + float2(slice / TableSize, 0), 0).rgb,
        colors.SampleLevel(filtered, inside + float2((slice + 1) / TableSize, 0), 0).rgb, place.z - slice);
}
