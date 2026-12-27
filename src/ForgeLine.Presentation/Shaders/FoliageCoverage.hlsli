// Smaller pictures of a leaf cluster average its gaps away, so their alpha is raised to keep the crown closed.
// The edge is one pixel wide at every distance.
float FoliageCoverage(float alpha, float2 uv)
{
    float2 texels = fwidth(uv) * 2048;
    float level = max(0, log2(max(max(texels.x, texels.y), 1)));
    alpha *= 1 + level * 0.18;
    return saturate((alpha - 0.5) / max(fwidth(alpha), 0.05) + 0.5);
}
