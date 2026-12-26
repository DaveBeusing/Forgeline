#include "Particle.hlsli"
cbuffer Frame : register(b0) { row_major float4x4 VP; float4 Right; float4 Up; float4 DepthSettings; float4 OutputSettings; };
struct Particle { float4 OriginAge : TEXCOORD0; float4 VelocityLife : TEXCOORD1; float4 Color : COLOR0; float4 Shape : TEXCOORD2; };
Output VSMain(Particle p, uint vertex : SV_VertexID) {
    float2 corners[4] = { float2(-1,-1), float2(-1,1), float2(1,-1), float2(1,1) };
    float age = p.OriginAge.w; float fraction = saturate(age / p.VelocityLife.w);
    float3 position = p.OriginAge.xyz + p.VelocityLife.xyz * age;
    position.y += .5 * p.Shape.y * age * age;
    if (p.Shape.z < 1.5) position.xz += sin(age * 2 + p.Shape.w) * min(age, 3) * .3;
    float size = p.Shape.x * (p.Shape.z < 1.5 ? 1 + fraction : p.Shape.z == 3 ? .5 + 1.5 * fraction :
        p.Shape.z >= 7 ? 1 : 1 - fraction * .3);
    float2 corner = corners[vertex];
    float3 right = Right.xyz, up = Up.xyz;
    float3 view = 0;
    bool grounded = p.Shape.z >= 7.5;
    if (grounded) {
        // Shadows and lasting marks lie on the slope; the velocity slot holds the surface normal.
        float3 normal = normalize(p.VelocityLife.xyz);
        position = p.OriginAge.xyz;
        right = normalize(cross(normal, float3(0,0,1)));
        up = cross(right, normal);
        // The camera in the frame of the mark lets the pixel shader project onto uneven ground.
        float3 eye = float3(Right.w, Up.w, DepthSettings.z) - position;
        view = float3(dot(eye, right), dot(eye, up), dot(eye, normal)) / size;
        size *= 1.3;
    }
    Output o; o.Position = mul(float4(position + (right * corner.x + up * corner.y) * size,1), VP);
    o.Uv = corner; o.Color = p.Color;
    float fadeIn = p.Shape.z == 2 || (p.Shape.z >= 5 && p.Shape.z < 7.5) ? 1 : smoothstep(0,.08,fraction);
    o.Color.a *= fadeIn * (1-fraction) * (p.Shape.z == 2 ? 1-fraction : 1);
    if (p.Shape.z == 6) o.Color.a *= 1 - fraction;
    if (p.Shape.z == 7) o.Color.a = p.Color.a * saturate((1 - fraction) * 4);
    if (p.Shape.z == 8) { float wave = sin(fraction * 3.14159265); o.Color.a = p.Color.a * wave * wave; }
    if (p.Shape.z == 3 || p.Shape.z == 5)
        o.Color.rgb = lerp(p.Color.rgb, p.Shape.z == 3 ? float3(.055,.045,.04) : float3(.13,.12,.11), smoothstep(.08,.65,fraction));
    if (p.Shape.z == 3) o.Color.rgb *= 1 + 1.6 * (1 - smoothstep(0,.4,fraction));
    if (p.Shape.z == 4)
        o.Color.rgb = lerp(float3(1.1,.48,.12), float3(.22,.09,.035), fraction);
    if (p.Shape.z == 0) o.Color.rgb *= .7 + .3 * fraction;
    if (p.Shape.z > 8.5) o.Color = p.Color;
    o.Shape = p.Shape; o.DepthSettings = float4(DepthSettings.xy, fraction, 0); o.OutputSettings = OutputSettings;
    if (grounded) {
        float3 light = float3(DepthSettings.w, 0, OutputSettings.w);
        o.Shape.xy = float2(dot(light, right), dot(light, up));
        o.DepthSettings.zw = view.xy; o.OutputSettings.w = view.z;
    }
    return o;
}
