// The scene keeps the share of sky light in its alpha. Corners take a part of it, and contact shadows take sunlight.
// open: visible share of the sky, visible share of the sun close to the surface.
float3 ShadeScene(float4 scene, float2 open) {
    float sky=saturate(scene.a);
    // Fire, glow and smoke have next to no sky light. Nothing on the ground shades them.
    float sun=(1-sky)*smoothstep(0.02,0.10,sky);
    return scene.rgb*(1-sky*(1-open.x)-sun*(1-open.y));
}
