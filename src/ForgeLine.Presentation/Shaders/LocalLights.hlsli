// Lights of GraphicsLocalLightFrame on terrain and objects. Needs PbrDirect.
#if LOCAL_LIGHTS
float3 LocalLighting(float3 position,float3 albedo,float metallic,float roughness,float3 n,float3 v) {
    float3 result=0;
    LocalLight light;
    LocalLightWalk walk=FindLocalLights(position);
    [loop] while(NextLocalLight(walk,light)) {
        float3 offset=light.Position-position;
        float share=dot(offset,offset)/(light.Radius*light.Radius);
        if(share>=1) continue;
        float3 direct=PbrDirect(albedo,metallic,roughness,n,v,PbrNormalize(offset,n));
        if(!any(direct>0)) continue;
        result+=direct*light.Color*(LocalLightFade(share)*LocalLightVisibility(light,position));
    }
    return result;
}
#endif
