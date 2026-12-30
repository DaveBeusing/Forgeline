// The sky of a daylight preset: haze at the horizon, the zenith above it and the glow around the sun. Everything follows
// from the light of the scene, so materials and water show the same sky. See SkyLight.cs.
struct SkyLight
{
    float3 Mean;      // what level ground receives from all of the sky. The accepted pictures are tuned to it.
    float3 Below;     // light from the ground
    float3 Horizon;
    float3 Zenith;
    float3 Glow;      // in the direction of the sun, without the sun itself
    float3 ToSun;
};

// The glow falls off with exp(sharpness * (cosine - 1)). Level ground receives this share of it when the sun is overhead.
static const float SkyGlowSharpness = 12, SkyGlowMean = 2 / SkyGlowSharpness, SkyGlowOfSun = .2;
static const float SkyHorizonMean = .1;    // the same for the horizon

// Snow on everything that faces up, from 0 to 1. It shares its number with the light from the ground.
float SceneSnow(float ground) { return ((uint)(ground * .5) & 15) / 15.0; }
float SceneMoss(float ground) { return ((uint)(ground * .5) >> 4 & 3) / 3.0; }
float SceneRain(float ground) { return (uint)(ground * .5) >> 6; }

bool SkyMapsTones(float packed) { return fmod(packed, 2) >= .5; }

SkyLight MakeSkyLight(float3 toSun, float3 sun, float3 mean, float ground, float packed)
{
    SkyLight sky;
    sky.Mean = mean; sky.Below = mean * fmod(ground, 2); sky.ToSun = toSun;
    uint code = (uint)(packed * .5);
    // A scene without a horizon has the same light from everywhere above.
    sky.Horizon = sky.Zenith = mean; sky.Glow = 0;
    if (code != 0)
    {
        float3 root = float3(code & 127, code >> 7 & 127, code >> 14 & 127) / 127;
        sky.Horizon = root * root;
        sky.Glow = sun * SkyGlowOfSun;
        // The zenith takes what is left, so the brightness of level ground does not change.
        sky.Zenith = max((mean - SkyHorizonMean * sky.Horizon - SkyGlowMean * sky.Glow * saturate(toSun.y)) / (1 - SkyHorizonMean), mean * .3);
    }
    return sky;
}

// Light from all directions on a rough surface. Walls that face the sun get more of it than others.
float3 SkyDiffuse(SkyLight sky, float3 normal)
{
    float up = saturate(normal.y * .5 + .5);
    return max(0, lerp(sky.Below, sky.Mean, up) + SkyGlowMean * sky.Glow * (saturate(dot(normal, sky.ToSun)) - saturate(sky.ToSun.y) * up));
}

// What a surface mirrors. The rougher it is, the more the picture blurs, until only the light from above and below is left.
float3 SkyReflection(SkyLight sky, float3 direction, float roughness)
{
    float low = 1 - saturate(direction.y);
    float3 above = lerp(lerp(sky.Zenith, sky.Horizon, low * low * low), sky.Mean, roughness);
    float up = saturate(.5 + .5 * direction.y / lerp(.08, 1, roughness));
    float alpha = roughness * roughness, blur = .5 / max(alpha * alpha, 1e-3);
    float sharpness = SkyGlowSharpness * blur / (SkyGlowSharpness + blur);
    float3 glow = sky.Glow * (sharpness / SkyGlowSharpness) * exp(sharpness * (dot(direction, sky.ToSun) - 1));
    return lerp(sky.Below, above + glow, up);
}
