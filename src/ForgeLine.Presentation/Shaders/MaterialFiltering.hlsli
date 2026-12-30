// spread: alpha of a relief texture, see WriteSpreadNormal in the asset compiler. Relief that is smaller than a pixel widens
// the highlight as much as it would have scattered the light.
float PbrSpreadRoughness(float roughness, float spread) {
    float missing=1-spread, wide=roughness*roughness;
    return sqrt(sqrt(saturate(wide*wide+min(2*missing*missing,0.36))));
}
float PbrSpecularRoughness(float roughness, float3 dx, float3 dy) {
    // Preserve the qualified normal-variance response; alternative
    // kernels need a demonstrated material and temporal improvement.
    float variance=0.25*max(dot(dx,dx),dot(dy,dy));
    return sqrt(saturate(roughness*roughness+variance));
}
