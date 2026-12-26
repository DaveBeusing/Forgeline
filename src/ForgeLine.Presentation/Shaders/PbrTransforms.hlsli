float3 PbrNormalize(float3 value, float3 fallback) {
    float lengthSquared=dot(value,value);
    return isfinite(lengthSquared) && lengthSquared>1e-12 ? value*rsqrt(lengthSquared) : fallback;
}
float3 PbrTransformNormal(float3 normal, float3x3 basis, out float orientation) {
    float3 a=cross(basis[1],basis[2]);
    float3 b=cross(basis[2],basis[0]);
    float3 c=cross(basis[0],basis[1]);
    orientation=dot(basis[0],a)<0 ? -1 : 1;
    return PbrNormalize(mul(normal,float3x3(a,b,c))*orientation,float3(0,1,0));
}
