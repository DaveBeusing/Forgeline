// Color and haze of the finished picture, shared by the single pass and by the passes with glow.
float3 Decode(float3 value) {
    return lerp(pow((value+0.055)/1.055,2.4),value/12.92,step(value,0.04045));
}
float3 Encode(float3 value) {
    return lerp(1.055*pow(max(value,0),1.0/2.4)-0.055,value*12.92,step(value,0.0031308));
}
float Luma(float3 value) { return dot(value,float3(0.2126,0.7152,0.0722)); }
float ColorDistance(float3 a, float3 b) {
    float3 delta=abs(a-b); return max(delta.r,max(delta.g,delta.b));
}
float4 NormalizeWeights(float4 weights, uint nearestIndex) {
    float total=dot(weights,1);
    if(all(isfinite(weights)) && all(weights>=0) && isfinite(total) && total>=1.17549435e-38)
        return weights/total;
    return float4(nearestIndex==0,nearestIndex==1,nearestIndex==2,nearestIndex==3);
}
float DepthContinuity(float depth, float referenceDepth) {
    float tolerance=max(0.0000001,referenceDepth*0.05);
    return saturate(1-abs(depth-referenceDepth)/tolerance);
}
float3 FilterDisplayLinear(float3 value, float3 north, float3 south,
    float3 west, float3 east, float edgeBlend) {
    float3 low=min(value,min(min(north,south),min(west,east)));
    float3 high=max(value,max(max(north,south),max(west,east)));
    float range=ColorDistance(high,low);
    // Chroma-aware detection also covers equal-luminance material edges.
    if(range>max(0.025,max(high.r,max(high.g,high.b))*0.125)) {
        bool vertical=ColorDistance(north,south)<ColorDistance(west,east);
        float3 first=vertical ? north : west, second=vertical ? south : east;
        bool detail=dot(value-first,value-second)>0 && ColorDistance(first,second)<range*0.25;
        float blend=edgeBlend*(detail ? 0.5 : 1);
        value=lerp(value,(first+second)*0.5,blend);
    }
    return value;
}
// Gives back the detail that averaging many shifted pictures takes. Edges may overshoot
// only by a part of their own height, or they would get a visible rim.
float3 SharpenDisplayLinear(float3 value, float3 north, float3 south, float3 west, float3 east, float strength) {
    float3 low=min(value,min(min(north,south),min(west,east)));
    float3 high=max(value,max(max(north,south),max(west,east)));
    float3 room=(high-low)*0.1;
    return saturate(clamp(value+strength*(value-(north+south+west+east)*0.25),low-room,high+room));
}
#if LOCAL_HAZE
float HazeField(float3 p) {
    float3 delta=(p-HazeCenter)/HazeRadius;
    float density=saturate(1-dot(delta,delta));
    return density*density;
}
float HazeOpticalDepth(float3 camera,float3 position,float startDistance) {
    float3 ray=position-camera; float rayLength=length(ray);
    if(rayLength<=startDistance || rayLength<.0001) return 0;
    float3 start=camera+ray*(startDistance/rayLength);
    float integral=(HazeField(start)+4*HazeField((start+position)*.5)+HazeField(position))/6;
    return HazeDensity*(rayLength-startDistance)*integral;
}
#endif
// Contrast around middle grey, saturation, and one tint each for dark and bright places.
float3 ApplyLook(float3 value, float4 shadowLook, float4 highlightLook) {
    if(all(shadowLook==1) && all(highlightLook==1)) return value;
    value=max(value,0)/0.18;
    // Bright places get a third of the contrast, or pale ground would burn out.
    value=0.18*pow(min(value,1),shadowLook.w)*pow(max(value,1),lerp(1,shadowLook.w,0.33));
    float luma=Luma(value);
    value=max(0,lerp(luma.xxx,value,highlightLook.w));
    // The square root spreads the blend evenly over what the eye sees as dark and bright.
    return value*lerp(shadowLook.rgb,highlightLook.rgb,smoothstep(0,1,sqrt(saturate(luma))));
}
#if ATMOSPHERE
// How much of a place the haze between it and the camera covers.
float HazeOpacity(float3 position, float quality, float3 camera, float density, float4 fog) {
    float length=max(0,distance(position,camera)-fog.x);
    float heightDensity=1;
    if(quality>1.5) {
        float heightSpan=abs(position.y-camera.y)*fog.z;
        float integral=heightSpan<0.001 ? 1-heightSpan*0.5 : (1-exp(-heightSpan))/heightSpan;
        heightDensity=exp(clamp(-(min(position.y,camera.y)-fog.y)*fog.z,-40,5))*integral;
    }
    float opticalDepth=length*density*heightDensity;
#if LOCAL_HAZE
    opticalDepth+=HazeOpticalDepth(camera,position,fog.x);
#endif
    return min(fog.w,1-exp(-min(80,opticalDepth)));
}
#endif
// White balance, tone mapping and the color mood. The value already includes the exposure. Settings.y selects the curve.
float3 Grade(float3 value, float4 settings, float4 grade, float4 shadowLook, float4 highlightLook) {
    value*=float3(1+grade.x,1+grade.y,1-grade.x);
    if(settings.y>=0.5)
        value=saturate((value*(2.51*value+0.03))/(value*(2.43*value+0.59)+0.14));
    else value=saturate(value);
    value=saturate(ApplyLook(value,shadowLook,highlightLook));
    value=saturate(lerp(Luma(value).xxx,value,grade.w));
    return saturate((value-0.18)*grade.z+0.18);
}
