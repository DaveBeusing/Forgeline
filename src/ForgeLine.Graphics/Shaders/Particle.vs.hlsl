#include "Particle.hlsli"
cbuffer Frame : register(b0) { row_major float4x4 VP; float4 Right; float4 Up; float4 DepthSettings; float4 OutputSettings; };
struct Particle { float4 OriginAge : TEXCOORD0; float4 VelocityLife : TEXCOORD1; float4 Color : COLOR0; float4 Shape : TEXCOORD2; };
// One picture of the sheet. It stands on its lower part, floats around its middle or lies on the ground.
Output Sheet(Particle p, float2 corner) {
    Picture picture = ReadPicture(p.Shape.z);
    float age = p.OriginAge.w, fraction = saturate(age / p.VelocityLife.w), size = p.Shape.x;
    float3 eye = float3(Right.w, Up.w, DepthSettings.z);
    float3 light = float3(DepthSettings.w, 0, OutputSettings.w);
    light.y = sqrt(saturate(1 - dot(light, light)));
    // Angles above eight belong to mirrored pictures.
    bool mirrored = p.Shape.w > 8;
    float sine, cosine; sincos(mirrored ? p.Shape.w - 16 : p.Shape.w, sine, cosine);
    float3 right = Right.xyz, up = Up.xyz, position, view = 0;
    if (picture.Lies) {
        float3 normal = normalize(p.VelocityLife.xyz);
        position = p.OriginAge.xyz;
        right = normalize(cross(float3(0,0,-1), normal)); up = cross(normal, right);
    }
    else position = p.OriginAge.xyz + p.VelocityLife.xyz * age + float3(0, .5 * p.Shape.y * age * age, 0);
    float3 turned = right * cosine + up * sine;
    up = up * cosine - right * sine; right = turned;
    float3 forward = cross(right, up);
    Output o;
    if (picture.Lies) {
        eye -= position;
        view = float3(dot(eye, right), dot(eye, up), dot(eye, forward)) / size;
        o.Position = mul(float4(position + (right * corner.x + up * corner.y) * size * 1.3, 1), VP);
    }
    else {
        if (picture.Stands) position += up * size * .5;
        float3 place = position + (right * corner.x + up * corner.y) * size;
        // Closer to the eye at the same place of the picture, so that the ground does not cut off the lower part.
        place = lerp(place, eye, saturate(size * (picture.Stands ? .8 : .5) / max(distance(place, eye), .01)) * .9);
        o.Position = mul(float4(place, 1), VP);
    }
    o.Uv = corner; o.Color = p.Color;
    o.Color.a *= saturate((1 - fraction) * 3.5);
    o.Shape = float4(mirrored ? -1 : 1, picture.Count, p.Shape.zw);
    o.DepthSettings = float4(DepthSettings.xy, fraction, 0); o.OutputSettings = OutputSettings;
    if (picture.Lies) { o.DepthSettings.zw = view.xy; o.OutputSettings.w = view.z; }
    o.Light = float4(dot(light, right) * o.Shape.x, dot(light, up), dot(light, forward), picture.First + fraction * (picture.Count - 1));
    o.Picture = corner;
    o.WorldPosition = position + (right * corner.x + up * corner.y) * size;
    return o;
}
Output Create(Particle p, uint vertex) {
    float2 corners[4] = { float2(-1,-1), float2(-1,1), float2(1,-1), float2(1,1) };
    if (p.Shape.z >= SheetKind) return Sheet(p, corners[vertex]);
    float age = p.OriginAge.w; float fraction = saturate(age / p.VelocityLife.w);
    float3 position = p.OriginAge.xyz + p.VelocityLife.xyz * age;
    position.y += .5 * p.Shape.y * age * age;
    if (p.Shape.z < 1.5 || p.Shape.z == 12) position.xz += normalize(float2(3.2, 1.4)) * min(age, 3) * .1;
    float size = p.Shape.x * (p.Shape.z < 1.5 ? 1 + fraction : p.Shape.z == 3 ? .5 + 1.5 * fraction :
        p.Shape.z == 11 ? max(.001, 1 - fraction) : p.Shape.z >= 7 ? 1 : 1 - fraction * .3);
    float2 corner = corners[vertex];
    if (p.Shape.z == 14) {
        float angle = p.Shape.w * 2 + age * 18;
        float2 thin = corner * float2(.35, 1);
        corner = float2(thin.x * cos(angle) - thin.y * sin(angle), thin.x * sin(angle) + thin.y * cos(angle));
    }
    float3 right = Right.xyz, up = Up.xyz;
    float3 view = 0; float along = 0;
    bool grounded = (p.Shape.z >= 7.5 && p.Shape.z < 10.5) || p.Shape.z == 13;
    if (p.Shape.z == 11 || p.Shape.z == 14.5) {
        float3 segment = p.VelocityLife.xyz;
        float3 start = p.OriginAge.xyz;
        if (p.Shape.y != 0) {
            float before = max(0, age - .12);
            start += p.VelocityLife.xyz * before + float3(0, .5 * p.Shape.y * before * before, 0);
            float3 end = p.OriginAge.xyz + p.VelocityLife.xyz * age + float3(0, .5 * p.Shape.y * age * age, 0);
            segment = end - start;
        }
        position = start + segment * .5;
        float segmentLength = max(length(segment), .00001);
        right = segment / segmentLength;
        float3 eye = float3(Right.w, Up.w, DepthSettings.z);
        float3 across = cross(right, eye - position);
        up = dot(across, across) > .000001 ? normalize(across) : Up.xyz;
        // One pattern runs through all pieces of a trail.
        if (p.Shape.y == 0) along = dot(position + segment * .5 * corner.x, right) / p.Shape.x;
        right *= segmentLength / (2 * size);
    }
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
    if (p.Shape.z == 15) {
        // The disc of a rotor hangs in the air; the velocity slot holds its axis.
        float3 axis = normalize(p.VelocityLife.xyz);
        right = normalize(cross(axis, abs(axis.y) < .9 ? float3(0,1,0) : float3(0,0,1)));
        up = cross(right, axis);
    }
    Output o; o.Position = mul(float4(position + (right * corner.x + up * corner.y) * size,1), VP);
    o.Uv = p.Shape.z == 14 ? corners[vertex] : corner; o.Color = p.Color;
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
    if ((p.Shape.z > 8.5 && p.Shape.z < 10.5) || p.Shape.z == 13 || p.Shape.z == 14.5 || p.Shape.z == 15) o.Color = p.Color;
    float3 sunDirection = float3(DepthSettings.w, 0, OutputSettings.w);
    sunDirection.y = sqrt(saturate(1 - dot(sunDirection, sunDirection)));
    o.Light = float4(dot(sunDirection, right), dot(sunDirection, up), dot(sunDirection, cross(right, up)), along);
    o.Picture = corner;
    o.WorldPosition = position + (right * corner.x + up * corner.y) * size;
    o.Shape = p.Shape; o.DepthSettings = float4(DepthSettings.xy, fraction, 0); o.OutputSettings = OutputSettings;
    if (grounded) {
        float3 light = float3(DepthSettings.w, 0, OutputSettings.w);
        o.Shape.xy = float2(dot(light, right), dot(light, up));
        o.Light.w = p.Shape.y;
        o.DepthSettings.zw = view.xy; o.OutputSettings.w = view.z;
    }
    return o;
}
Output VSMain(Particle p, uint vertex : SV_VertexID) {
    // An alpha of two or more also says for how many particles this one stands, see GraphicsParticle.StandFor.
    float layers = 1;
    if (p.Color.w >= 2) {
        float packed = p.Color.w - 2;
        layers = floor(packed) / 64;
        p.Color.w = frac(packed);
    }
    Output o = Create(p, vertex);
    if (o.DepthSettings.w == 0) o.DepthSettings.w = layers;
    return o;
}
