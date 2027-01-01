#include "PbrTransforms.hlsli"
#include "MaterialFiltering.hlsli"
static const float PbrPi=3.14159265359;
float PbrPow5(float value) { float square=value*value; return square*square*value; }
float3 PbrFresnel(float3 f0,float cosine) { return f0+(1-f0)*PbrPow5(1-saturate(cosine)); }
float3 PbrDirect(float3 albedo,float metallic,float roughness,float3 n,float3 v,float3 l) {
    float noL=saturate(dot(n,l)), noV=saturate(dot(n,v));
    if(noL<=0 || noV<=0) return 0;
    float3 h=PbrNormalize(v+l,n);
    float noH=saturate(dot(n,h)), voH=saturate(dot(v,h));
    float alpha=max(0.045,roughness); alpha*=alpha;
    float a2=alpha*alpha;
    float noH2=noH*noH;
    float denominator=(1-noH2)+a2*noH2;
    float distribution=a2/(PbrPi*denominator*denominator);
    float visibility=0.5/max(noL*sqrt(noV*noV*(1-a2)+a2)+noV*sqrt(noL*noL*(1-a2)+a2),1e-6);
    float3 fresnel=PbrFresnel(lerp(0.04.xxx,albedo,metallic),voH);
    float3 diffuse=(1-fresnel)*(1-metallic)*albedo/PbrPi;
    return (diffuse+distribution*visibility*fresnel)*noL;
}
// How much light of an even surrounding a surface mirrors, for a reflectance of 1 (x) and the part that is there at a
// reflectance of 0 because of the flat view (y). Fitted to the integral of the reflection in PbrDirect.
float2 PbrMirrored(float roughness,float noV) {
    float lost=pow(roughness,1.321)*(9.818-36.594*noV+roughness*(99.825*noV-5.213))/(1+noV*(15.075+34.655*noV)+46.14*roughness);
    float flat=pow(1-noV,4.629-3.094*roughness)*exp(-roughness*(1.163+5.146*roughness))/(1-.938*roughness*roughness);
    float all=saturate(1-lost);
    return float2(all,min(flat,all));
}
// Light of the surroundings. Light that rough metal mirrors more than once is not lost, so a white surface in white
// surroundings stays white at every roughness.
float3 PbrAmbient(float3 albedo,float metallic,float roughness,float noV,float3 diffuse,float3 mirrored,float open) {
    float2 share=PbrMirrored(max(0.045,roughness),max(noV,0.03));
    float missing=1-share.x;
    // Metal with its own color, and in the last channel everything else. Only that has a color below what it mirrors.
    float4 f0=float4(albedo,0.04);
    float4 once=f0*(share.x-share.y)+share.y, mean=f0+(1-f0)/21;
    float4 again=once*mean/(1-missing*mean)*missing;
    return lerp(once.aaa,once.rgb,metallic)*mirrored*open+
        lerp(again.a+albedo*(1-once.a-again.a),again.rgb,metallic)*diffuse;
}
float3 PbrEncode(float3 value) {
    value=max(value,0);
    return lerp(value*12.92,1.055*pow(max(value,0.0031308),1.0/2.4)-0.055,step(0.0031308.xxx,value));
}

#include "SkyLight.hlsli"
#include "LocalLights.hlsli"

#if AMBIENT_SHARE
// Set by the lighting: how much of the color is sky light, which ambient occlusion may darken.
static float SceneAmbientShare = 0;
#define SURFACE_ALPHA(opacity) SceneAmbientShare
#else
#define SURFACE_ALPHA(opacity) (opacity)
#endif

#ifdef FOLIAGE
// Set by the material: 1 for leaves, 0 for bark.
static float LeafShare = 0;
// Sunlight that comes through the leaves. It is yellower than reflected light and strongest against the sun.
// The crown shades itself in the shadow map, but part of the light still finds its way through.
float3 LeafLight(float3 albedo,float3 n,float3 v,float3 l,float shadow) {
    float against=saturate(dot(-v,l)); against*=against;
    return albedo*float3(1.15,1.1,.55)*LeafShare*(.25+.75*shadow)*(.55*saturate(.5-.5*dot(n,l))+.5*against)/PbrPi;
}
#endif

#ifndef GROUND_SURFACE
// Set by the material: uniforms stay free of snow and vehicles shake off a part of it.
static float SnowShare = 1;
// Only what stands still has thin places, because they belong to the place and not to the object.
static float SnowWorn = 0;
static const float3 SnowColor = float3(.66,.70,.76);
float SnowNoise(float2 p) {
    float2 cell=floor(p), f=frac(p); f=f*f*(3-2*f);
    uint2 c=(uint2)(int2)cell; uint4 h=uint4(c.x,c.x+1,c.x,c.x+1)*0x9e3779b1u^uint4(c.y,c.y,c.y+1,c.y+1)*0x85ebca77u;
    h=(h^(h>>15))*0x2c1b3c6du; h^=h>>13;
    float4 v=(h&0xffff)/65535.0;
    return lerp(lerp(v.x,v.y,f.x),lerp(v.z,v.w,f.x),f.y);
}
// Snow lies on what faces up. The relief of the material breaks its edge, and wind and wheels wear thin places into it.
void ApplySnow(float ground,float3 n,float ao,float3 p,inout float3 albedo,inout float roughness,inout float metallic) {
    float snow=SceneSnow(ground)*SnowShare*smoothstep(.42,.80,n.y-(1-ao)*.25);
    float3 white=SnowColor;
    [branch] if(SnowWorn>0) {
        float2 at=p.xz+p.y*.6;
        // Turned against each other, so that no row or square shows.
        float drifts=SnowNoise(float2(at.x*.8-at.y*.6,at.x*.6+at.y*.8)*.9);
        float patches=SnowNoise(float2(at.x*.6+at.y*.8,at.y*.6-at.x*.8)*.16+drifts*.25)*.72+drifts*.28;
        snow*=1-SnowWorn*smoothstep(.45,.73,patches);
        white*=.90+.14*drifts;
    }
    albedo=lerp(albedo,white,snow);
    roughness=lerp(roughness,.8,snow);
    metallic*=1-snow;
}
// Only old houses and walls have moss. It starts in the joints and where the rain runs down.
static float MossShare = 0;
static const float3 MossColor = float3(.105,.130,.035);
void ApplyMoss(float ground,float3 n,float ao,float3 p,inout float3 albedo,inout float roughness,inout float metallic) {
    float moss=SceneMoss(ground)*MossShare;
    [branch] if(moss<=0) return;
    float2 side=float2(p.x+p.z,p.y*1.7), top=p.xz;
    float2 at=n.y>.6?top:side;
    float patches=.5+.25*(sin(at.x*.53+1.9*sin(at.y*.37+p.y*.2))+sin(at.y*.71+1.6*sin(at.x*.43+2)));
    float cushions=.5+.25*(sin(at.x*5.3+1.7*sin(at.y*4.1))+sin(at.y*6.7+1.5*sin(at.x*5.9)));
    float grown=smoothstep(.50,.86,patches+cushions*.22+(1-ao)*.55-(n.y>.25?.06:.24));
    albedo=lerp(albedo*(1-.18*moss*smoothstep(.35,.7,patches)),MossColor*(.7+.6*cushions),grown*moss*.85);
    roughness=lerp(roughness,.95,grown*moss);
    metallic*=1-grown*moss;
}
#endif

float3 ApplySceneLighting(float3 albedo,float3 worldNormal,float3 geometricNormal,float ao,float roughness,float metallic,
    float3 emissive,float4 light,float4 directionalAmbient,float4 ambientExposure,float2 groundTone,
    float3 worldPosition,float3 viewVector) {
    float3 n=PbrNormalize(worldNormal,float3(0,1,0));
    float3 v=PbrNormalize(viewVector,n), l=PbrNormalize(light.xyz,float3(0,1,0));
    albedo=saturate(albedo); metallic=saturate(metallic); roughness=saturate(roughness);
#ifndef GROUND_SURFACE
    [branch] if(groundTone.x>=2) {
        ApplySnow(groundTone.x,n,saturate(ao),worldPosition,albedo,roughness,metallic);
        ApplyMoss(groundTone.x,n,saturate(ao),worldPosition,albedo,roughness,metallic);
    }
#endif
    float rain=SceneRain(groundTone.x)*saturate(n.y)*(1-metallic);
    albedo*=1-.22*rain;
    roughness=lerp(roughness,max(.22,roughness*.6),rain);
#if WORLD_ENVIRONMENT
    float wet=WorldWetness*saturate(n.y)*(1-metallic);
    albedo*=1-.15*wet;
    roughness=lerp(roughness,max(.28,roughness*.65),wet);
#endif
    // Screen-space normal variance broadens subpixel specular lobes without history or extra samples.
    float3 dx=ddx(n), dy=ddy(n);
    roughness=PbrSpecularRoughness(roughness,dx,dy);
    float2 shadow=SampleDirectionalShadow(worldPosition,PbrNormalize(geometricNormal,n),l);
    // Rain falls from closed clouds. Wet ground mirrors their glow, not the disc of the sun.
    float3 direct=PbrDirect(albedo,metallic,max(roughness,.5*SceneRain(groundTone.x)),n,v,l)*directionalAmbient.rgb*light.w*shadow.x;
#ifdef FOLIAGE
    direct+=LeafLight(albedo,n,v,l,shadow.x)*directionalAmbient.rgb*light.w;
#endif
#if LOCAL_LIGHTS
    direct+=LocalLighting(worldPosition,albedo,metallic,roughness,n,v);
#endif
    float noV=saturate(dot(n,v));
    SkyLight sky=MakeSkyLight(l,directionalAmbient.rgb*light.w,ambientExposure.rgb*directionalAmbient.w,groundTone.x,groundTone.y);
    // Rough surfaces mirror more of what lies straight above them.
    float3 mirror=PbrNormalize(lerp(reflect(-v,n),n,roughness*roughness),n);
    ao=saturate(ao);
    float open=saturate(pow(noV+ao,exp2(-16*roughness-1))-1+ao);
    float3 ambient=PbrAmbient(albedo,metallic,roughness,noV,SkyDiffuse(sky,n)*ao,SkyReflection(sky,mirror,roughness),open)*shadow.y;
    float3 color=max(0,direct+ambient+emissive);
#if AMBIENT_SHARE
    float3 luminance=float3(0.2126,0.7152,0.0722);
    SceneAmbientShare=saturate(dot(ambient,luminance)/max(dot(color,luminance),1e-6));
#endif
#if LINEAR_SCENE
    return color;
#else
    color*=ambientExposure.w;
    if(SkyMapsTones(groundTone.y)) color=saturate((color*(2.51*color+0.03))/(color*(2.43*color+0.59)+0.14));
    else color=saturate(color);
    return PbrEncode(color);
#endif
}
float3 ApplySceneLighting(float3 albedo,float3 worldNormal,float ao,float roughness,float metallic,
    float3 emissive,float4 light,float4 directionalAmbient,float4 ambientExposure,float2 groundTone,
    float3 worldPosition,float3 viewVector) {
    return ApplySceneLighting(albedo,worldNormal,worldNormal,ao,roughness,metallic,emissive,
        light,directionalAmbient,ambientExposure,groundTone,worldPosition,viewVector);
}
